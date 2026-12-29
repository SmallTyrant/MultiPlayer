import Foundation
import Darwin

/// Ultra-lightweight loopback (`127.0.0.1`) HTTP server that serves rewritten HLS master `.m3u8`
/// playlists to `AVPlayer`. Because it binds strictly to `INADDR_LOOPBACK` (`127.0.0.1`), it never
/// triggers iOS's Local Network permission prompt and lets `AVPlayer` load max-resolution-first
/// master playlists (including separate `#EXT-X-MEDIA:TYPE=AUDIO` tracks) over standard HTTP.
final class LocalHlsManifestServer: @unchecked Sendable {
    static let shared = LocalHlsManifestServer()

    private let lock = NSLock()
    private var manifests: [String: Data] = [:]
    private var manifestOrder: [String] = []
    private var serverSocket: Int32 = -1
    private(set) var port: UInt16 = 0
    private let acceptQueue = DispatchQueue(label: "com.smalltyrant.multiplayer.hlsproxy", qos: .userInitiated)

    private init() {
        startIfNeeded()
    }

    func register(manifestText: String) -> URL? {
        lock.lock()
        startIfNeededLocked()
        let activePort = port
        guard activePort > 0, let data = manifestText.data(using: .utf8) else {
            lock.unlock()
            return nil
        }

        let id = UUID().uuidString.lowercased()
        manifests[id] = data
        manifestOrder.append(id)
        // Keep last 24 manifests to bound memory
        while manifestOrder.count > 24 {
            let old = manifestOrder.removeFirst()
            manifests.removeValue(forKey: old)
        }
        lock.unlock()

        return URL(string: "http://127.0.0.1:\(activePort)/\(id).m3u8")
    }

    private func startIfNeeded() {
        lock.lock()
        startIfNeededLocked()
        lock.unlock()
    }

    private func startIfNeededLocked() {
        guard serverSocket < 0 else { return }

        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { return }

        var yes: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        var noSigPipe: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &noSigPipe, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = 0 // Ephemeral OS-assigned port
        addr.sin_addr = in_addr(s_addr: inet_addr("127.0.0.1"))

        let bindResult = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                bind(fd, sockPtr, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindResult == 0, listen(fd, 16) == 0 else {
            close(fd)
            return
        }

        var boundAddr = sockaddr_in()
        var boundLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        let nameResult = withUnsafeMutablePointer(to: &boundAddr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                getsockname(fd, sockPtr, &boundLen)
            }
        }
        guard nameResult == 0 else {
            close(fd)
            return
        }

        self.serverSocket = fd
        self.port = UInt16(bigEndian: boundAddr.sin_port)

        acceptQueue.async { [weak self] in
            self?.acceptLoop(listenFd: fd)
        }
    }

    private func acceptLoop(listenFd: Int32) {
        while true {
            var clientAddr = sockaddr_in()
            var clientLen = socklen_t(MemoryLayout<sockaddr_in>.size)
            let clientFd = withUnsafeMutablePointer(to: &clientAddr) { ptr in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sockPtr in
                    accept(listenFd, sockPtr, &clientLen)
                }
            }
            if clientFd < 0 {
                if errno == EINTR { continue }
                break
            }
            handleClient(fd: clientFd)
        }
    }

    private func handleClient(fd: Int32) {
        var noSigPipe: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &noSigPipe, socklen_t(MemoryLayout<Int32>.size))
        defer { close(fd) }

        var buffer = [UInt8](repeating: 0, count: 2048)
        let bytesRead = recv(fd, &buffer, buffer.count - 1, 0)
        guard bytesRead > 0 else { return }

        let request = String(decoding: buffer.prefix(bytesRead), as: UTF8.self)
        let firstLine = request.split(separator: "\r\n", maxSplits: 1).first ?? ""
        let parts = firstLine.split(separator: " ")
        guard parts.count >= 2 else { return }

        var path = String(parts[1])
        if let qIdx = path.firstIndex(of: "?") {
            path = String(path[..<qIdx])
        }
        let id = path
            .trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            .replacingOccurrences(of: ".m3u8", with: "")

        lock.lock()
        let body = manifests[id]
        lock.unlock()

        guard let payload = body else {
            let notFound = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
            _ = notFound.withCString { send(fd, $0, strlen($0), 0) }
            return
        }

        let header =
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: application/vnd.apple.mpegurl\r\n" +
            "Content-Length: \(payload.count)\r\n" +
            "Cache-Control: no-cache\r\n" +
            "Connection: close\r\n\r\n"

        _ = header.withCString { send(fd, $0, strlen($0), 0) }
        payload.withUnsafeBytes { rawBuf in
            if let base = rawBuf.baseAddress {
                _ = send(fd, base, payload.count, 0)
            }
        }
    }
}

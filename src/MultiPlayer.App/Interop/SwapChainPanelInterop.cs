using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace MultiPlayer.App.Interop;

/// <summary>
/// Native WinUI 3 ISwapChainPanelNative and IDXGISwapChain2 COM interop
/// for binding libmpv's D3D11 composition swapchain into a XAML SwapChainPanel.
/// </summary>
internal static unsafe class SwapChainPanelInterop
{
    // Microsoft.UI.Xaml.Controls.ISwapChainPanelNative IID: 63aad0b8-7c24-40ff-85a8-640d944cc325
    private static readonly Guid IidSwapChainPanelNative = new("63aad0b8-7c24-40ff-85a8-640d944cc325");

    // IDXGISwapChain2 IID: a8be2ac4-199f-4946-b331-79599fb98de7
    private static readonly Guid IidDxgiSwapChain2 = new("a8be2ac4-199f-4946-b331-79599fb98de7");

    [StructLayout(LayoutKind.Sequential)]
    private struct DxgiMatrix3x2F
    {
        public float M11, M12;
        public float M21, M22;
        public float M31, M32;
    }

    public static void SetSwapChain(SwapChainPanel panel, nint swapChainPtr)
    {
        if (panel is null) return;

        var winrtObj = (IWinRTObject)panel;
        nint thisPtr = winrtObj.NativeObject.ThisPtr;
        if (thisPtr == nint.Zero) return;

        int hr = Marshal.QueryInterface(thisPtr, IidSwapChainPanelNative, out nint panelNativePtr);
        if (hr < 0 || panelNativePtr == nint.Zero)
        {
            Marshal.ThrowExceptionForHR(hr);
        }

        try
        {
            // IUnknown has 3 vtable slots (QI, AddRef, Release); SetSwapChain is slot 3.
            nint* vtable = *(nint**)panelNativePtr;
            var setSwapChain = (delegate* unmanaged[Stdcall]<nint, nint, int>)vtable[3];
            int setHr = setSwapChain(panelNativePtr, swapChainPtr);
            if (setHr < 0)
            {
                Marshal.ThrowExceptionForHR(setHr);
            }
        }
        finally
        {
            Marshal.Release(panelNativePtr);
        }
    }

    public static void SetInverseCompositionScale(nint swapChainPtr, float scaleX, float scaleY)
    {
        if (swapChainPtr == nint.Zero) return;
        if (scaleX <= 0.01f || scaleY <= 0.01f) return;

        int hr = Marshal.QueryInterface(swapChainPtr, IidDxgiSwapChain2, out nint sc2Ptr);
        if (hr < 0 || sc2Ptr == nint.Zero)
            return;

        try
        {
            // IDXGISwapChain2 vtable:
            // IUnknown (0..2), IDXGIObject (3..6), IDXGIDeviceSubObject (7),
            // IDXGISwapChain (8..17), IDXGISwapChain1 (18..28),
            // IDXGISwapChain2: SetSourceSize(29), GetSourceSize(30), SetMaximumFrameLatency(31),
            // GetMaximumFrameLatency(32), GetFrameLatencyWaitableObject(33), SetMatrixTransform(34)
            var matrix = new DxgiMatrix3x2F
            {
                M11 = 1.0f / scaleX,
                M12 = 0f,
                M21 = 0f,
                M22 = 1.0f / scaleY,
                M31 = 0f,
                M32 = 0f
            };

            nint* vtable = *(nint**)sc2Ptr;
            var setMatrix = (delegate* unmanaged[Stdcall]<nint, DxgiMatrix3x2F*, int>)vtable[34];
            setMatrix(sc2Ptr, &matrix);
        }
        finally
        {
            Marshal.Release(sc2Ptr);
        }
    }
}

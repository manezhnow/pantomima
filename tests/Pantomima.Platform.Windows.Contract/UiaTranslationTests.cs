using System.Runtime.InteropServices;
using Pantomima.Ports;

namespace Pantomima.Platform.Windows.Contract;

/// Uia.Call and Uia.Local turn every COM failure into a port failure, whatever .NET exception type
/// source-generated COM gives the HRESULT. The cTrader regression of PR 104 was E_INVALIDARG arriving
/// as ArgumentException and passing through as an internal error. No app needed.
[TestFixture]
public sealed class UiaTranslationTests
{
    private static readonly int[] HResults =
    [
        unchecked((int)0x80070057), // E_INVALIDARG -> ArgumentException
        unchecked((int)0x80004001), // E_NOTIMPL -> NotImplementedException
        unchecked((int)0x80004002), // E_NOINTERFACE -> InvalidCastException
        unchecked((int)0x80070005), // E_ACCESSDENIED -> UnauthorizedAccessException
        unchecked((int)0x80004003), // E_POINTER -> NullReferenceException
        unchecked((int)0x8007000E), // E_OUTOFMEMORY -> OutOfMemoryException
        unchecked((int)0x80004005), // E_FAIL -> COMException
        unchecked((int)0x8000FFFF), // E_UNEXPECTED
        unchecked((int)0x80131505), // UIA_E_TIMEOUT
        unchecked((int)0x80040201), // UIA_E_ELEMENTNOTAVAILABLE
        unchecked((int)0x80131509), // UIA_E_INVALIDOPERATION
        unchecked((int)0x80040204), // UIA_E_NOTSUPPORTED
        unchecked((int)0x800706BA), // RPC_S_SERVER_UNAVAILABLE
        unchecked((int)0x80010108), // RPC_E_DISCONNECTED
    ];

    [TestCaseSource(nameof(HResults))]
    public void A_failed_cross_process_call_is_a_port_failure_naming_the_call(int hr)
    {
        var thrown = Marshal.GetExceptionForHR(hr)!;
        var e = Assert.Throws<PlatformException>(() => Uia.Call<int>("FindItemByProperty", () => throw thrown));
        Assert.That(e!.Message, Does.StartWith("FindItemByProperty"), $"0x{hr:X8} came as {thrown.GetType().Name}");
    }

    [TestCaseSource(nameof(HResults))]
    public void A_failed_in_process_call_is_a_port_failure_too(int hr)
    {
        var thrown = Marshal.GetExceptionForHR(hr)!;
        Assert.Throws<PlatformException>(() => Uia.Local<int>("CreatePropertyCondition", () => throw thrown));
    }
}

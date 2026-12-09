using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

// ComVariant (a VARIANT by value) needs it; every P/Invoke here is LibraryImport, which marshals the
// same either way.
[assembly: System.Runtime.CompilerServices.DisableRuntimeMarshalling]

namespace Pantomima.Platform.Windows.Native;

// UI Automation's COM API (UIAutomationClient.h), declared by hand as source-generated COM
// ([GeneratedComInterface]), so the adapter works under trimming and NativeAOT. Built-in COM interop
// (the Interop.UIAutomationClient PIA) does not.
//
// Only the slots the adapter calls have real signatures. Every other slot before them is a
// ReservedNN placeholder that keeps the vtable layout: NN is the vtable slot (0-2 are IUnknown). The
// slot order was read from the PIA's metadata (Interop.UIAutomationClient 10.19041.0), which tlbimp
// emits in vtable order. Placeholders are never called. Methods that are not [PreserveSig] throw on a
// failed HRESULT the way built-in COM did (COMException, TimeoutException for UIA_E_TIMEOUT,
// InvalidOperationException for UIA_E_INVALIDOPERATION), so Uia.Call's translation is unchanged.

internal enum TreeScope
{
    Element = 1,
    Children = 2,
    Descendants = 4,
    Subtree = Element | Children | Descendants,
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaPoint
{
    public int X, Y;
}

[StructLayout(LayoutKind.Sequential)]
internal struct UiaRect
{
    public int Left, Top, Right, Bottom;
}

[GeneratedComInterface]
[Guid("352FFBA8-0973-437C-A61F-F64CAFD81DF9")]
#pragma warning disable CA1040 // a condition is passed around, never called: no methods to declare
internal partial interface IUIAutomationCondition
{
}
#pragma warning restore CA1040

[GeneratedComInterface]
[Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE")]
internal partial interface IUIAutomation
{
    int CompareElements(IUIAutomationElement el1, IUIAutomationElement el2); // 3: a BOOL
    void Reserved04();
    void Reserved05();
    IUIAutomationElement ElementFromHandle(nint hwnd); // 6
    IUIAutomationElement? ElementFromPoint(UiaPoint pt); // 7
    void Reserved08();
    void Reserved09();
    IUIAutomationElement ElementFromHandleBuildCache(nint hwnd, IUIAutomationCacheRequest cacheRequest); // 10
    void Reserved11();
    void Reserved12();
    void Reserved13();
    void Reserved14();
    void Reserved15();
    IUIAutomationTreeWalker GetRawViewWalker(); // 16
    IUIAutomationCondition GetRawViewCondition(); // 17
    void Reserved18();
    void Reserved19();
    IUIAutomationCacheRequest CreateCacheRequest(); // 20
    void Reserved21();
    void Reserved22();
    IUIAutomationCondition CreatePropertyCondition(int propertyId, ComVariant value); // 23
    void Reserved24();
    IUIAutomationCondition CreateAndCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2); // 25
    void Reserved26();
    void Reserved27();
    IUIAutomationCondition CreateOrCondition(IUIAutomationCondition condition1, IUIAutomationCondition condition2); // 28
    void Reserved29();
    void Reserved30();
    void Reserved31();
    void Reserved32();
    void Reserved33();
    void Reserved34();
    void Reserved35();
    void Reserved36();
    void Reserved37();
    void Reserved38();
    void Reserved39();
    void Reserved40();
    void Reserved41();
    void Reserved42();
    void Reserved43();
    void Reserved44();
    void Reserved45();
    void Reserved46();
    void Reserved47();
    void Reserved48();
    void Reserved49();
    void Reserved50();
    void Reserved51();
    void Reserved52();
    void Reserved53();
    void Reserved54();
    void Reserved55();
    void Reserved56();
    void Reserved57();
}

[GeneratedComInterface]
[Guid("34723AFF-0C9D-49D0-9896-7AB52DF8CD8A")]
internal partial interface IUIAutomation2 : IUIAutomation
{
    int GetAutoSetFocus(); // 58
    void SetAutoSetFocus(int value); // 59
    uint GetConnectionTimeout(); // 60
    void SetConnectionTimeout(uint value); // 61
    uint GetTransactionTimeout(); // 62
    void SetTransactionTimeout(uint value); // 63
}

[GeneratedComInterface]
[Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E")]
internal partial interface IUIAutomationElement
{
    void SetFocus(); // 3
    void Reserved04();
    void Reserved05();
    void Reserved06();
    void Reserved07();
    void Reserved08();
    IUIAutomationElement BuildUpdatedCache(IUIAutomationCacheRequest cacheRequest); // 9
    void Reserved10();
    void Reserved11();
    ComVariant GetCachedPropertyValue(int propertyId); // 12: the caller disposes the variant
    void Reserved13();
    nint GetCurrentPatternAs(int patternId, in Guid riid); // 14: an owned reference, or 0
    void Reserved15();
    void Reserved16();
    void Reserved17();
    void Reserved18();
    IUIAutomationElementArray? GetCachedChildren(); // 19: null when no children were cached
    void Reserved20();
    void Reserved21();
    void Reserved22();
    void Reserved23();
    void Reserved24();
    void Reserved25();
    void Reserved26();
    void Reserved27();
    void Reserved28();
    void Reserved29();
    void Reserved30();
    void Reserved31();
    void Reserved32();
    void Reserved33();
    void Reserved34();
    void Reserved35();
    void Reserved36();
    void Reserved37();
    void Reserved38();
    void Reserved39();
    void Reserved40();
    void Reserved41();
    void Reserved42();
    void Reserved43();
    void Reserved44();
    void Reserved45();
    void Reserved46();
    void Reserved47();
    void Reserved48();
    void Reserved49();
    void Reserved50();
    void Reserved51();
    void Reserved52();
    void Reserved53();
    void Reserved54();
    void Reserved55();
    void Reserved56();
    void Reserved57();
    void Reserved58();
    void Reserved59();
    void Reserved60();
    void Reserved61();
    void Reserved62();
    void Reserved63();
    void Reserved64();
    void Reserved65();
    void Reserved66();
    void Reserved67();
    void Reserved68();
    void Reserved69();
    void Reserved70();
    void Reserved71();
    void Reserved72();
    void Reserved73();
    void Reserved74();
    UiaRect GetCachedBoundingRectangle(); // 75
}

[GeneratedComInterface]
[Guid("B32A92B5-BC25-4078-9C08-D7EE95C48E03")]
internal partial interface IUIAutomationCacheRequest
{
    void AddProperty(int propertyId); // 3
    void Reserved04();
    void Reserved05();
    void Reserved06();
    void SetTreeScope(TreeScope scope); // 7
    void Reserved08();
    void SetTreeFilter(IUIAutomationCondition filter); // 9
}

[GeneratedComInterface]
[Guid("14314595-B4BC-4055-95F2-58F2E42C9855")]
internal partial interface IUIAutomationElementArray
{
    int GetLength(); // 3
    IUIAutomationElement GetElement(int index); // 4
}

[GeneratedComInterface]
[Guid("FB377FBE-8EA6-46D5-9C73-6499642D3059")]
internal partial interface IUIAutomationInvokePattern
{
    void Invoke(); // 3
}

[GeneratedComInterface]
[Guid("94CF8058-9B8D-4AB9-8BFD-4CD0A33C8C70")]
internal partial interface IUIAutomationTogglePattern
{
    void Toggle(); // 3
}

[GeneratedComInterface]
[Guid("A8EFA66A-0FDA-421A-9194-38021F3578EA")]
internal partial interface IUIAutomationSelectionItemPattern
{
    void Select(); // 3
}

[GeneratedComInterface]
[Guid("619BE086-1F4E-4EE4-BAFA-210128738730")]
internal partial interface IUIAutomationExpandCollapsePattern
{
    void Expand(); // 3
    void Collapse(); // 4
}

[GeneratedComInterface]
[Guid("A94CD8B1-0844-4CD6-9D2D-640537AB39E9")]
internal partial interface IUIAutomationValuePattern
{
    void SetValue([MarshalAs(UnmanagedType.BStr)] string value); // 3
}

[GeneratedComInterface]
[Guid("5ED5202E-B2AC-47A6-B638-4B0BF140D78E")]
internal partial interface IUIAutomationSelectionPattern
{
    IUIAutomationElementArray? GetCurrentSelection(); // 3
}

[GeneratedComInterface]
[Guid("32EBA289-3583-42C9-9C59-3B6D9A1E9B6A")]
internal partial interface IUIAutomationTextPattern
{
    void Reserved03();
    void Reserved04();
    void Reserved05();
    void Reserved06();
    IUIAutomationTextRange GetDocumentRange(); // 7
}

[GeneratedComInterface]
[Guid("A543CC6A-F4AE-494B-8239-C814481187A8")]
internal partial interface IUIAutomationTextRange
{
    void Reserved03();
    void Reserved04();
    void Reserved05();
    void Reserved06();
    void Reserved07();
    void Reserved08();
    void Reserved09();
    void Reserved10();
    void Reserved11();
    [return: MarshalAs(UnmanagedType.BStr)]
    string GetText(int maxLength); // 12
}

[GeneratedComInterface]
[Guid("4042C624-389C-4AFC-A630-9DF854A541FC")]
internal partial interface IUIAutomationTreeWalker
{
    IUIAutomationElement? GetParentElement(IUIAutomationElement element); // 3: null above the root
}

[GeneratedComInterface]
[Guid("C690FDB2-27A8-423C-812D-429773C9084E")]
internal partial interface IUIAutomationItemContainerPattern
{
    IUIAutomationElement? FindItemByProperty(IUIAutomationElement? startAfter, int propertyId, ComVariant value); // 3: null when none
}

[GeneratedComInterface]
[Guid("6BA3D7A6-04CF-4F11-8793-A8D1CDE9969F")]
internal partial interface IUIAutomationVirtualizedItemPattern
{
    void Realize(); // 3
}

[GeneratedComInterface]
[Guid("B488300F-D015-4F19-9C29-BB595E3645EF")]
internal partial interface IUIAutomationScrollItemPattern
{
    void ScrollIntoView(); // 3
}

internal static unsafe partial class Ole32
{
    internal const uint CLSCTX_INPROC_SERVER = 1;
    internal const uint COINIT_MULTITHREADED = 0;
    internal static readonly Guid CLSID_CUIAutomation = new("FF48DBA4-60EF-4201-AA87-54103EEF594E");
    internal static readonly Guid CLSID_CUIAutomation8 = new("E22AD333-B25F-460C-83D0-0581107395C9");

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    internal static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint instance);

    /// A managed wrapper for an owned COM pointer; the pointer's own reference is released.
    internal static T Wrap<T>(nint unknown) where T : class
    {
        try
        {
            return ComInterfaceMarshaller<T>.ConvertToManaged((void*)unknown)
                ?? throw new InvalidCastException($"no {typeof(T).Name}");
        }
        finally
        {
            Marshal.Release(unknown);
        }
    }
}

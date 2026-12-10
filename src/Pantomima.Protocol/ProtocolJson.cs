using System.Text.Json.Serialization;
using Pantomima.Model;

namespace Pantomima.Protocol;

/// Source-generated JSON metadata for every params and result type (reflection-free, AOT-safe).
/// Strict on input: nullable annotations and required constructor parameters are enforced.
[JsonSourceGenerationOptions(
    // A node nests as an object and its children array: 64 levels of JSON is 31 levels of UI (cTrader goes deeper).
    MaxDepth = 1024,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip)]
[JsonSerializable(typeof(NoParams))]
[JsonSerializable(typeof(LaunchParams))]
[JsonSerializable(typeof(ActivateParams))]
[JsonSerializable(typeof(AttachParams))]
[JsonSerializable(typeof(CloseParams))]
[JsonSerializable(typeof(SnapshotParams))]
[JsonSerializable(typeof(CountParams))]
[JsonSerializable(typeof(ClickParams))]
[JsonSerializable(typeof(FillParams))]
[JsonSerializable(typeof(ExpectParams))]
[JsonSerializable(typeof(PressParams))]
[JsonSerializable(typeof(TypeParams))]
[JsonSerializable(typeof(KeyboardPressParams))]
[JsonSerializable(typeof(KeyboardTypeParams))]
[JsonSerializable(typeof(AppParams))]
[JsonSerializable(typeof(HelloResult))]
[JsonSerializable(typeof(LaunchResult))]
[JsonSerializable(typeof(AttachResult))]
[JsonSerializable(typeof(EmptyResult))]
[JsonSerializable(typeof(SnapshotResult))]
[JsonSerializable(typeof(CountResult))]
[JsonSerializable(typeof(ActionResult))]
[JsonSerializable(typeof(ExpectResult))]
[JsonSerializable(typeof(ScreenshotResult))]
[JsonSerializable(typeof(ForegroundResult))]
[JsonSerializable(typeof(StatsResult))]
[JsonSerializable(typeof(ErrorData))]
public sealed partial class ProtocolJson : JsonSerializerContext
{
    /// The depth every reader of a protocol line allows; the same as the serializer's (MaxDepth above).
    public static System.Text.Json.JsonDocumentOptions Document { get; } = new() { MaxDepth = 1024 };
}

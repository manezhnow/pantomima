using System.Text.Json.Serialization;

namespace Pantomima.Model;

/// Source-generated (reflection-free, trim- and AOT-safe) JSON metadata for every wire type.
[JsonSourceGenerationOptions(
    // A node nests as an object and its children array: 64 levels of JSON is 31 levels of UI (cTrader goes deeper).
    MaxDepth = 1024,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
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
[JsonSerializable(typeof(Node))]
public sealed partial class WireJson : JsonSerializerContext;

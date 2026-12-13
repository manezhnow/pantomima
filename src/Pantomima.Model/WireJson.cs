using System.Text.Json.Serialization;

namespace Pantomima.Model;

/// Source-generated (reflection-free, trim- and AOT-safe) JSON metadata for every wire type.
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    MaxDepth = WireLimits.MaxDepth)]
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

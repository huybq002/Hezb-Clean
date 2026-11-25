using System.Text.Json.Serialization;

namespace HezbClean.Booster.Core.Configuration;

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(Settings))]
public sealed partial class CoreJsonContext : JsonSerializerContext;

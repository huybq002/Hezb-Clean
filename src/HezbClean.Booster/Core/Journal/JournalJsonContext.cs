using System.Text.Json.Serialization;

namespace HezbClean.Booster.Core.Journal;

/// <summary>Compact (single-line) output: the journal is JSON Lines, one entry per line.</summary>
[JsonSourceGenerationOptions(WriteIndented = false, UseStringEnumConverter = true)]
[JsonSerializable(typeof(JournalEntry))]
internal sealed partial class JournalJsonContext : JsonSerializerContext;

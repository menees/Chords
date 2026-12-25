using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Menees.Chords.Db;

/// <summary>Reads and writes the canonical, stable catalog JSON representation.</summary>
public static class DatabaseJson
{
	private static readonly JsonSerializerOptions Options = CreateOptions();

	/// <summary>Serializes and validates a database using stable property and enum names.</summary>
	public static string Serialize(ChordDatabase database)
	{
		DatabaseValidation.ThrowIfInvalid(database);
		return JsonSerializer.Serialize(database, Options) + "\n";
	}

	/// <summary>Migrates, deserializes, and validates database JSON.</summary>
	public static ChordDatabase Deserialize(string json) => Deserialize(json, out _);

	/// <summary>Reads a catalog and indicates whether its on-disk schema needs upgrading.</summary>
	public static ChordDatabase Deserialize(string json, out bool upgraded)
	{
		ChordDatabase database;
		try
		{
			using JsonDocument document = JsonDocument.Parse(json);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				throw new DatabaseFormatException("The database JSON root must be an object.");
			}

			int version = document.RootElement.TryGetProperty("schemaVersion", out JsonElement value) ? value.GetInt32() : 0;
			if (version > ChordDatabase.CurrentSchemaVersion)
			{
				throw new UnsupportedSchemaVersionException(version);
			}

			// The v2 conversion needs the actual charts. Reading a remote catalog must remain side-effect free.
			upgraded = version < ChordDatabase.LegacySchemaVersion;
			database = (!upgraded
				? document.RootElement.Deserialize<ChordDatabase>(Options)
				: DatabaseSchema.Migrate(JsonNode.Parse(json)!).Deserialize<ChordDatabase>(Options))
				?? throw new DatabaseFormatException("The database JSON did not contain an object.");
		}
		catch (JsonException exception)
		{
			throw new DatabaseFormatException("The database JSON does not match the schema.", exception);
		}

		DatabaseValidation.ThrowIfInvalid(database);
		return database;
	}

	private static JsonSerializerOptions CreateOptions()
	{
		DefaultJsonTypeInfoResolver resolver = new();
		resolver.Modifiers.Add(DatabaseJsonDefaults.Configure);
		JsonSerializerOptions result = new()
		{
			PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
			PropertyNameCaseInsensitive = false,
			WriteIndented = true,
			IndentCharacter = '\t',
			IndentSize = 1,
			TypeInfoResolver = resolver,
			DefaultIgnoreCondition = JsonIgnoreCondition.Never,
			UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		};
		result.Converters.Add(new SourceMetadataJsonConverter());
		result.Converters.Add(new OffsetDateTimeJsonConverter());
		result.Converters.Add(new JsonStringEnumConverter());
		return result;
	}
}

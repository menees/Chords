using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

namespace Menees.Chords;

/// <summary>Creates an explicit v2 fixture for tests of old imports, assignments and reconciliation.</summary>
internal static class LegacyBookFixture
{
	internal static async Task<BookLocation> CreateLegacyBookAsync(
		this IBookStore store, string name, Guid deviceId, CancellationToken token)
	{
		BookLocation location = await store.CreateBookAsync(name, deviceId, token);
		string json = await store.ReadDatabaseJsonAsync(location, token);
		ChordDatabase legacy = DatabaseJson.Deserialize(json);
		legacy.SchemaVersion = ChordDatabase.LegacySchemaVersion;
		await store.CommitMetadataAsync(location, json, legacy, token);
		return location;
	}
}

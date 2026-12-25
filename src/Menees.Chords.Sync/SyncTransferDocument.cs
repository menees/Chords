#region Using Directives

using System.Text.Json.Serialization;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Sync;

/// <summary>Versioned, bound payload. Receipts are separate so progress does not rewrite the catalogs.</summary>
internal sealed class SyncTransferDocument
{
	#region Internal Data

	internal const int SharedTargetSchema = 2;
	internal const int SplitTargetSchema = 3;

	#endregion

	#region Private Data

	private string localJson = string.Empty;
	private string targetJson = string.Empty;
	private string? cloudJson;
	private ChordDatabase? localDatabase;
	private ChordDatabase? targetDatabase;
	private ChordDatabase? cloudDatabase;
	private ChordDatabase? cloudTargetDatabase;

	#endregion

	#region Public Properties

	public int SchemaVersion { get; set; } = SharedTargetSchema;

	public Guid Id { get; set; } = Guid.NewGuid();

	public Guid BookId { get; set; }

	public Guid DeviceId { get; set; }

	public Guid RecoveryEpoch { get; set; }

	public Guid CloudLeaseToken { get; set; }

	public CloudReplicaIdentity? Target { get; set; }

	public SyncDirection Direction { get; set; }

	public string LocalCatalogHash { get; set; } = string.Empty;

	public string TargetCatalogHash { get; set; } = string.Empty;

	public string? CloudCatalogHash { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? CloudTargetCatalogHash { get; set; }

	[JsonIgnore]
	public string LocalJson
	{
		get
		{
			return this.localJson;
		}

		set
		{
			this.localJson = value;
			this.localDatabase = null;
		}
	}

	[JsonIgnore]
	public string TargetJson
	{
		get
		{
			return this.targetJson;
		}

		set
		{
			this.targetJson = value;
			this.targetDatabase = null;
		}
	}

	[JsonIgnore]
	public string? CloudJson
	{
		get
		{
			return this.cloudJson;
		}

		set
		{
			this.cloudJson = value;
			this.cloudDatabase = null;
		}
	}

	[JsonIgnore]
	public string? CloudTargetJson { get; set; }

	[JsonIgnore]
	public string CloudCommitJson => this.CloudTargetJson ?? this.TargetJson;

	public SyncItemReceipt? CloudCatalog { get; set; }

	public List<SyncTransferAsset> Assets { get; set; } = [];

	public List<SyncConflict> Conflicts { get; set; } = [];

	public int RecoveryCount { get; set; }

	#endregion

	#region Internal Methods

	internal ChordDatabase GetLocalDatabase() => this.localDatabase ??= DatabaseJson.Deserialize(this.LocalJson);

	internal ChordDatabase GetTargetDatabase()
		=> this.targetDatabase ??= this.TargetJson == this.LocalJson ? this.GetLocalDatabase() : DatabaseJson.Deserialize(this.TargetJson);

	internal ChordDatabase? GetCloudDatabase()
		=> this.CloudJson is null
			? null
			: this.cloudDatabase ??= this.CloudJson == this.LocalJson ? this.GetLocalDatabase() : DatabaseJson.Deserialize(this.CloudJson);

	internal ChordDatabase GetCloudTargetDatabase() => this.CloudTargetJson is null
		? this.GetTargetDatabase()
		: this.cloudTargetDatabase ??= this.CloudTargetJson == this.CloudJson ? this.GetCloudDatabase()! : DatabaseJson.Deserialize(this.CloudTargetJson);

	internal void SetParsedTarget(ChordDatabase database) => this.targetDatabase = database;

	internal void SetParsedCloudTarget(ChordDatabase database) => this.cloudTargetDatabase = database;

	#endregion
}

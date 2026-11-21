namespace Menees.Chords.Sync;

/// <summary>Identifies work within a manual sync or cloud-book download.</summary>
public enum BookSyncPhase
{
	/// <summary>A message without a specific phase.</summary>
	Unspecified,

	/// <summary>Reads the cloud book and reconciles any interrupted cloud changes.</summary>
	Comparing,

	/// <summary>Stages and verifies sheets needed by the transfer.</summary>
	PreparingSheets,

	/// <summary>Transfers prepared sheets to the cloud.</summary>
	UploadingSheets,

	/// <summary>Verifies and commits the cloud catalog.</summary>
	SavingCloud,

	/// <summary>Checks and removes sheets retired by the committed cloud catalog.</summary>
	CleaningCloud,

	/// <summary>Commits the local book.</summary>
	SavingDevice,

	/// <summary>Finishes the operation and opens or refreshes the local book.</summary>
	Finishing,

	/// <summary>Checks or establishes the cloud connection.</summary>
	Connecting,

	/// <summary>Stores the sync checkpoint for this device.</summary>
	SavingState,
}

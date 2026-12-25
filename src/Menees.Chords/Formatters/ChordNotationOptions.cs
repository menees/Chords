namespace Menees.Chords.Formatters;

/// <summary>Selects the ordered notation labels used to display a chord.</summary>
public sealed class ChordNotationOptions
{
	#region Constructors

	/// <summary>Creates a single-notation or paired display.</summary>
	/// <param name="primary">The first or only notation to display.</param>
	/// <param name="secondary">The optional notation to display in parentheses.</param>
	public ChordNotationOptions(Notation primary, Notation? secondary = null)
	{
		if (!Enum.IsDefined(primary))
		{
			throw new ArgumentOutOfRangeException(nameof(primary));
		}

		if (secondary is Notation alternate && !Enum.IsDefined(alternate))
		{
			throw new ArgumentOutOfRangeException(nameof(secondary));
		}

		if (primary == secondary)
		{
			throw new ArgumentException("The secondary notation must differ from the primary notation.", nameof(secondary));
		}

		this.Primary = primary;
		this.Secondary = secondary;
	}

	#endregion

	#region Public Properties

	/// <summary>Gets the first or only notation to display.</summary>
	public Notation Primary { get; }

	/// <summary>Gets the optional notation to display in parentheses.</summary>
	public Notation? Secondary { get; }

	/// <summary>Gets the optional starting key before any in-sheet key changes.</summary>
	/// <remarks>When unset, the formatter uses the first declared key or infers it from the first named chord.</remarks>
	public Key? InitialKey { get; init; }

	#endregion
}

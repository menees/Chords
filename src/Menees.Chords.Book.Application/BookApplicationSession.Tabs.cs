#region Using Directives

using System.Threading;
using System.Threading.Tasks;
using Menees.Chords.Db;

#endregion

namespace Menees.Chords.Book.Application;

public sealed partial class BookApplicationSession
{
	#region Private Data

	private const string LegacySearch = "search";
	private const string BooleanSearch = "booleanSearch";

	#endregion

	#region Public Methods

	public IReadOnlyList<BookSongGroup> GroupSongs(IReadOnlyList<Guid> songIds, string field)
		=> (this.groupingIndex ??= new(this.Database ?? throw new InvalidOperationException("No book is open."))).Group(songIds, field);

	public IReadOnlyList<Guid> SortSongs(
		IReadOnlyList<Guid> songIds, string field, bool descending = false, IReadOnlyDictionary<Guid, DateTimeOffset>? lastAccessedUtc = null)
		=> (this.groupingIndex ??= new(this.Database ?? throw new InvalidOperationException("No book is open.")))
			.Sort(songIds, field, descending, lastAccessedUtc);

	public IReadOnlyList<CustomTabCatalogItem> GetCustomTabs()
		=>
		[
			.. (this.Database ?? throw new InvalidOperationException("No book is open.")).CustomTabs
				.OrderBy(tab => tab.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(tab => tab.Id)
				.Select(tab => new CustomTabCatalogItem(
					tab.Id,
					tab.Name,
					tab.Filter?.Value ?? string.Empty,
					tab.GroupBy,
					IsSupported(tab),
					tab.Sort.FirstOrDefault()?.Field ?? "title",
					tab.Sort.FirstOrDefault()?.Descending ?? false)
				{
					UseLegacySearchSyntax = tab.Filter is { Operator: LegacySearch, Value: string filter }
						&& BookSearchQuery.UsesBooleanSyntax(filter),
				}),
		];

	public async Task<Guid> SaveCustomTabAsync(
		Guid? id, string name, string search, string? groupBy, Guid deviceId, CancellationToken cancellationToken = default)
		=> await this.SaveCustomTabAsync(id, name, search, groupBy, "title", false, deviceId, cancellationToken).ConfigureAwait(false);

	public async Task<Guid> SaveCustomTabAsync(
		Guid? id, string name, string search, string? groupBy, string sortBy, bool sortDescending, Guid deviceId, CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(name);
		ArgumentNullException.ThrowIfNull(search);
		if (groupBy is not null && !BookGroupingIndex.Fields.ContainsKey(groupBy))
		{
			throw new ArgumentException("Choose a supported catalog grouping field.", nameof(groupBy));
		}

		if (!BookGroupingIndex.SortFields.ContainsKey(sortBy))
		{
			throw new ArgumentException("Choose a supported catalog sort field.", nameof(sortBy));
		}

		Guid savedId = id ?? Guid.CreateVersion7();
		await this.MutateMetadataAsync(
			(database, now) =>
			{
				CustomTab tab;
				if (id is null)
				{
					tab = new() { Id = savedId };
					database.CustomTabs.Add(tab);
				}
				else
				{
					tab = database.CustomTabs.Single(item => item.Id == savedId);
					if (!IsSupported(tab))
					{
						throw new InvalidOperationException("This saved tab uses an unsupported filter or sort. Save a new tab instead.");
					}
				}

				tab.Name = name.Trim();
				if (tab.Filter?.Value != search)
				{
					string searchOperator = LegacySearch;
					if (BookSearchQuery.UsesBooleanSyntax(search))
					{
						_ = BookBooleanSearch.Parse(search);
						searchOperator = BooleanSearch;
					}

					tab.Filter = new() { Operator = searchOperator, Value = search };
				}

				tab.GroupBy = groupBy;
				tab.Sort = [new() { Field = sortBy, Descending = sortDescending }];
				tab.Revision = NextRevision(tab.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken).ConfigureAwait(false);
		return savedId;
	}

	public Task DeleteCustomTabAsync(Guid id, Guid deviceId, CancellationToken cancellationToken = default)
		=> this.MutateMetadataAsync(
			(database, now) =>
			{
				CustomTab tab = database.CustomTabs.Single(item => item.Id == id);
				database.CustomTabs.Remove(tab);
				AddTombstone(database, tab.Id, nameof(CustomTab), tab.Revision, deviceId, now);
			},
			deviceId,
			cancellationToken);

	#endregion

	#region Private Methods

	private static bool IsSupported(CustomTab tab)
		=> (tab.Filter is null || (tab.Filter.Operator is LegacySearch or BooleanSearch && tab.Filter.Field is null && tab.Filter.Children.Count == 0))
			&& (tab.GroupBy is null || BookGroupingIndex.Fields.ContainsKey(tab.GroupBy))
			&& tab.Sort.Count <= 1 && tab.Sort.All(sort => BookGroupingIndex.SortFields.ContainsKey(sort.Field));

	#endregion
}

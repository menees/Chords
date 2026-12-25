# Compare and retain song sheets

Open **Manage Sheet** or **Manage Sheets** from the song menu to rename or locate a sheet in File Explorer. When the song has multiple sheets, you can preview a selected version. You can edit the active text chart here. For a song with multiple sheets, choose **Compare Sheets**. With two sheets, the comparison opens directly. With more sheets, select one and choose another from the same song. A recovery appears to the left of its current counterpart. The heading shows the sheet’s original edit time and the time sync preserved it.

Text comparisons show aligned lines and highlight additions, removals and changes. Select text within either side to copy a range, or use **Copy Left Text** or **Copy Right Text** to copy that side's original decoded text, including its line endings. Source markup is displayed as text. The comparison is read-only; close it before editing a retained sheet.

Each side shows its filename, edit time, active/archived status and available sync recovery time. PDF sheets receive side-by-side previews rather than a PDF difference calculation. A mixed text/PDF pair receives separate previews.

- **Keep Left** or **Keep Right** confirms one atomic operation: make that sheet active and default, delete the other through a tombstone, and redirect song/instrument/setlist preferences to the retained sheet.
- **Keep Both** keeps the active chart and archives the alternate. An archived sheet stays available for comparison.
- A successful **Keep** returns to Manage Sheets. Cancel or copy text to stay in the comparison.

Keeping a recovery sheet removes the automatic `Recovered ` prefix. When the original name is already in use by another retained sheet, the recovered sheet gets a numbered name such as `Set List Start (2).cho`.

Retaining sheets never changes their authored bytes. The app refuses a stale catalog or changed source rather than discarding edits made after the comparison opened. Sync the confirmed resolution to carry its catalog changes and deletion tombstone to the other PC.

Text capture supports 4 MB per sheet. Line highlighting supports 20,000 lines per side and bounds divergent comparisons; larger line differences fall back to full read-only source without highlights. Oversized text sheets need an external viewer. PDF previews use the existing offline PDF viewer.

## When sync preserves a sheet

Each song has at most one active chart. Separate arrangements have their own songs. Ordinary saves update the current chart without creating a previous-save copy.

When two devices have different edits to the same sheet, sync keeps one version active and preserves the other as an archived recovery sheet. A directional sync can also preserve an edit on the side it overwrites. If a transfer is interrupted and the books change before it resumes, sync can preserve the captured sheets before comparing the books again.

Search for `recovery:true` to find songs with recovery sheets or `archivedfiles:true` for other archived sheets. Use **Compare Sheets** to review the differences and choose what to keep.

If the song has no active chart, select the recovery sheet and choose **Restore**. This works even when it is the only sheet. ChordBook verifies the file, makes it the active chart and removes the recovery marker and automatic filename prefix. The song and sheet keep their identities and all other sheets stay in place.

## Acceptance

Automated disposable filesystem tests cover exact bytes, stale catalogs, externally changed originals, cancellation, tombstones, default/preference changes and unrelated locked assets. The native WebView smoke checks line alignment, highlights, encoded source and independent text selection. On November 21, Bill confirmed live two-PC recovery acceptance after more than a week of successful use. Physical Surface comparison interaction and touch/DPI checks are part of Windows/Surface acceptance. Comparison actions currently use descriptive text pending Bill's icon choices.

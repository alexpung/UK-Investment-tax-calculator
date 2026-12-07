namespace InvestmentTaxCalculator.Services;

/// <summary>
/// Asks the user which share each tax event without an ISIN belongs to, when its ticker was used by more than one
/// share. The calculation service is a singleton and cannot use Radzen's scoped dialog service, so this bridges to
/// <c>AmbiguousIsinPromptHost</c>, which opens the dialog, in the same way <see cref="ToastService"/> bridges to
/// notifications.
/// </summary>
public class AmbiguousIsinPromptService
{
    /// <summary>
    /// Set by the host component: shows the entries and returns true once the user chose a share for every entry,
    /// false if they cancelled.
    /// </summary>
    public Func<IReadOnlyList<AmbiguousIsinEntry>, Task<bool>>? Handler { get; set; }

    /// <summary>
    /// Returns true once every entry has <see cref="AmbiguousIsinEntry.SelectedIsin"/> set; false if the user cancelled
    /// or no dialog can be shown.
    /// </summary>
    public async Task<bool> AskAsync(IReadOnlyList<AmbiguousIsinEntry> entries)
    {
        if (Handler is null) return false;
        return await Handler(entries) && entries.All(entry => !string.IsNullOrEmpty(entry.SelectedIsin));
    }
}

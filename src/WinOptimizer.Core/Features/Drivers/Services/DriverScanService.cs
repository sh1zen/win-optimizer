using WinOptimizer.Core.Features.Drivers.Interfaces;
using WinOptimizer.Core.Features.Drivers.Models;

namespace WinOptimizer.Core.Features.Drivers.Services;

/// <summary>Finds unassigned packages and reads the enabled sources for driver offers.</summary>
public sealed class DriverScanService(IDriverInventorySource inventorySource, IEnumerable<IDriverUpdateSource> sources) : IDriverScanService
{
    public async Task<DriverSources> DetectSourcesAsync(CancellationToken ct)
    {
        var inventory = await inventorySource.ReadForSourceDetectionAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return SupportedSources(inventory).Aggregate((DriverSources)0, (mask, source) => mask | source.Source);
    }

    private IEnumerable<IDriverUpdateSource> SupportedSources(DriverInventory inventory) =>
        sources.Where(source => source.Supports(inventory));

    public async Task<DriverScanReport> ScanAsync(DriverScanOptions options, IProgress<DriverScanProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new("Drivers_Inventory") { Phase = DriverScanPhase.DetectDevices });
        var inventory = await inventorySource.ReadAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var boundInfs = inventory.Devices.Select(device => device.InfName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unreferenced = inventory.BindingsComplete
            ? inventory.Packages.Where(package => !package.Inbox && !package.BootCritical && !boundInfs.Contains(package.PublishedName)).ToArray()
            : [];
        var disconnected = inventory.Devices.Where(device => !device.Present).ToArray();
        var context = new DriverDiscoveryContext(inventory, options);
        var enabled = (options.DetectSourcesAutomatically()
            ? SupportedSources(inventory)
            : sources.Where(source => options.Sources.HasFlag(source.Source))).ToArray();
        var searches = new DriverUpdateSearchResult[enabled.Length];
        progress?.Report(new("Drivers_SearchingUpdates")
        {
            Phase = DriverScanPhase.CheckSources,
            DetectedDevices = inventory.Devices
        });
        await Parallel.ForEachAsync(Enumerable.Range(0, enabled.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, async (index, token) =>
            {
                try { searches[index] = await enabled[index].SearchAsync(context, progress, token).ConfigureAwait(false); }
                catch (DriverScanException ex) { searches[index] = new([], [ex.Message]) { State = DriverSourceState.Unavailable }; }
            }).ConfigureAwait(false);

        var candidates = DriverCatalogMatching.Deduplicate(searches.SelectMany(search => search.Updates)).ToArray();
        List<string> notices = [.. inventory.Notices];
        if (!string.IsNullOrWhiteSpace(inventory.System.BiosVersion))
            notices.Add($"BIOS · {inventory.System.BiosVersion}");
        ct.ThrowIfCancellationRequested();
        progress?.Report(new("Drivers_PreparingResults") { Phase = DriverScanPhase.PrepareResults });
        var rejected = candidates.Where(candidate => candidate.Catalog?.Verification is DriverVerification.Failed or DriverVerification.Unsupported)
            .SelectMany(candidate => candidate.Catalog!.References.Where(reference => reference.Source != DriverSources.WindowsUpdate)
                .Select(reference => (reference.Source, candidate.Title, Catalog: candidate.Catalog!)))
            .ToLookup(item => item.Source);
        var outcomes = searches.Select((search, index) =>
        {
            var source = enabled[index].Source;
            var problems = rejected[source].ToArray();
            List<string> details = [.. search.Notices, .. problems.Select(item =>
                $"{item.Title}: {(item.Catalog.VerificationDetail.Length > 0 ? item.Catalog.VerificationDetail : "Package verification did not complete successfully.")}")];
            var state = search.State != DriverSourceState.Success ? search.State :
                problems.Any(item => item.Catalog.Verification == DriverVerification.Failed) ? DriverSourceState.VerificationFailed :
                    details.Count > search.Notices.Count ? DriverSourceState.Partial : DriverSourceState.Success;
            return new DriverSourceOutcome(source, state, search.Updates.Count, details, search.SupportPage);
        }).ToArray();
        notices.AddRange(outcomes.SelectMany(outcome => outcome.Notices));
        var (updates, excluded) = DriverCatalogMatching.ClassifyCandidates(candidates, inventory, options, ct);
        var (pending, eligibleOffers) = DriverCatalogMatching.PendingCandidates(candidates, inventory, ct);
        return new(inventory, unreferenced, disconnected, updates,
            outcomes.Any(outcome => outcome.State is DriverSourceState.Success or DriverSourceState.Partial or DriverSourceState.Stale or DriverSourceState.VerificationFailed),
            excluded - eligibleOffers, notices, options)
        {
            Sources = outcomes,
            PendingUpdates = pending
        };
    }
}

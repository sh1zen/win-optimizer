using System.Globalization;
using System.Text.RegularExpressions;
using WinOptimizer.Core.Features.Drivers.Models;

namespace WinOptimizer.Core.Features.Drivers.Services;

/// <summary>Evaluates declared targets and exact ordered identifiers from applicable INF Models sections.</summary>
public static class DriverCatalogMatching
{
    public static bool Targets(DriverTarget target, DriverSystemContext system) =>
        (target.Architecture.Length == 0 || target.Architecture.Equals(system.Architecture, StringComparison.OrdinalIgnoreCase)) &&
        MatchesWindows(target.Os, system) &&
        (target.MinBuild is null || system.Build >= target.MinBuild) &&
        (target.MaxBuild is null || system.Build > 0 && system.Build <= target.MaxBuild) &&
        MatchesIdentity(target, system);

    private static bool MatchesIdentity(DriverTarget target, DriverSystemContext system)
    {
        if (target.Oem.Length == 0)
            return target.Model.Length == 0 || ModelKeys(system).Contains(target.Model, StringComparer.OrdinalIgnoreCase);

        // A system vendor and a board product can describe two different manufacturers.
        return (target.Oem.Equals(system.Manufacturer, StringComparison.OrdinalIgnoreCase) &&
                (target.Model.Length == 0 || ModelKeys(system, includeBoard: false).Contains(target.Model, StringComparer.OrdinalIgnoreCase))) ||
               (target.Oem.Equals(system.BoardManufacturer, StringComparison.OrdinalIgnoreCase) &&
                (target.Model.Length == 0 || target.Model.Equals(system.BoardProduct, StringComparison.OrdinalIgnoreCase)));
    }

    // Catalogs can specify a release without a numeric build range. Mixed releases
    // and publisher-specific labels retain their explicit architecture/build constraints.
    private static bool MatchesWindows(string os, DriverSystemContext system) => os.Trim().ToUpperInvariant() switch
    {
        "WINDOWS 10" or "WIN10" => system.ProductType is 0 or 1 && system.Build is >= 10240 and < 22000,
        "WINDOWS 11" or "WIN11" => system.ProductType is 0 or 1 && system.Build >= 22000,
        _ => true
    };

    public static IEnumerable<string> ModelKeys(DriverSystemContext system) => ModelKeys(system, includeBoard: true);

    private static IEnumerable<string> ModelKeys(DriverSystemContext system, bool includeBoard)
    {
        yield return system.Model;
        yield return system.Sku;
        if (includeBoard) yield return system.BoardProduct;
        if (!system.Manufacturer.Equals("LENOVO", StringComparison.OrdinalIgnoreCase)) yield break;
        var fields = system.Sku.Split('_');
        var marker = Array.FindIndex(fields, field => field.Equals("MT", StringComparison.OrdinalIgnoreCase));
        var code = marker >= 0 && marker + 1 < fields.Length ? fields[marker + 1] :
            system.Sku.Length == 4 ? system.Sku :
            system.Model.Length >= 4 && system.Model.All(char.IsAsciiLetterOrDigit) ? system.Model[..4] : "";
        if (code.Length == 4 && char.IsAsciiDigit(code[0]) && code.All(char.IsAsciiLetterOrDigit))
            yield return "MT_" + code;
    }

    public static IEnumerable<DriverIdentifier> Identifiers(DriverDevice device) =>
        device.HardwareIds.Select((id, index) => new DriverIdentifier(id, DriverIdentifierKind.Hardware, index))
            .Concat(device.CompatibleIds.Select((id, index) => new DriverIdentifier(id, DriverIdentifierKind.Compatible, index)));

    public static DriverUpdateMatch Evaluate(DriverUpdate update, DriverInventory inventory)
    {
        var catalog = update.Catalog;
        var native = catalog?.References.Any(reference => reference.Source == DriverSources.WindowsUpdate) == true;
        if (catalog is not null && !Targets(catalog.Target, inventory.System))
            return new(update, []) { Applicability = DriverApplicability.Incompatible };

        var present = inventory.Devices.Where(device => device.Present).ToArray();
        var components = catalog is { Verification: DriverVerification.Verified or DriverVerification.Unsupported } ? catalog.Components : [];
        var comparisons = new List<DriverDeviceMatch>();
        var listedIds = catalog?.ListedHardwareIds ?? [];
        var listed = new HashSet<string>(listedIds, StringComparer.OrdinalIgnoreCase);
        if (update.HardwareId.Length != 0) listed.Add(update.HardwareId);
        var hinted = new List<DriverDevice>();
        foreach (var device in present)
        {
            var ids = Identifiers(device).ToArray();
            var isListed = ids.Any(id => listed.Contains(id.Value));
            if (native && (listed.Count > 0 && !isListed ||
                update.ClassName.Length > 0 && !update.ClassName.Equals(device.ClassName, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (isListed) hinted.Add(device);
            var installed = Array.FindIndex(ids, id => id.Value.Equals(device.MatchingDeviceId, StringComparison.OrdinalIgnoreCase));
            foreach (var component in components)
            {
                // Driver IDs and compatible IDs use their original positions and exact string equality.
                var match = (from target in InstallTargets(component)
                             from deviceId in ids
                             from infId in target.Identifiers
                             where deviceId.Value.Equals(infId.Value, StringComparison.OrdinalIgnoreCase)
                             let release = ReleasePreference(target.Section?.Date ?? component.Date, target.Section?.Version ?? component.Version)
                             orderby infId.Kind, deviceId.Kind, deviceId.Order, infId.Order, release descending
                             select (deviceId, infId, target.Section)).FirstOrDefault();
                if (match.deviceId is null) continue;
                var relation = device.DriverProvider.Length > 0 && component.Provider.Length > 0 &&
                    !device.DriverProvider.Equals(component.Provider, StringComparison.OrdinalIgnoreCase)
                    ? DriverVersionRelation.NotComparable : Compare(device, component.ClassName,
                        match.Section?.Version ?? component.Version, match.Section?.Date ?? component.Date);
                var position = Array.IndexOf(ids, match.deviceId);
                comparisons.Add(new(device, component, match.deviceId, match.infId, relation,
                    installed >= 0 && position < installed)
                { InstallSection = match.Section, LessSpecificIdentifier = installed >= 0 && position > installed });
            }
        }

        if (native) return new(update, hinted) { Applicability = DriverApplicability.WindowsUpdate, Comparisons = comparisons };
        if (comparisons.Count == 0)
            return new(update with { Certification = DriverCertification.Unverified }, hinted) { Applicability = catalog?.Verification == DriverVerification.Verified
                ? DriverApplicability.Incompatible : DriverApplicability.Unknown };

        var matchingComponents = comparisons.Select(match => match.Component).Distinct().ToArray();
        var certification = catalog?.Verification == DriverVerification.Verified &&
            matchingComponents.All(component => component.Certification == DriverCertification.Whql)
            ? DriverCertification.Whql : DriverCertification.Unverified;
        var versions = comparisons.Select(match => match.Version).Distinct().ToArray();
        return new(update with { Version = versions.Length == 1 ? versions[0] : "", Certification = certification },
            comparisons.Select(match => match.Device).Distinct().ToArray())
        { Applicability = DriverApplicability.PackageMatch, Comparisons = comparisons };
    }

    /// <summary>Retains INF-wide evidence for legacy components and components without model-level data.</summary>
    private static IEnumerable<(DriverInstallSection? Section, DriverIdentifier[] Identifiers)> InstallTargets(DriverComponent component) =>
        component.InstallSections.Length == 0 ? [(null, component.Identifiers)] :
            component.InstallSections.Select(section => ((DriverInstallSection?)section, section.Identifiers));

    public static DriverVersionRelation Compare(DriverDevice device, string className, string version, string date)
    {
        if (className.Length == 0 || !className.Equals(device.ClassName, StringComparison.OrdinalIgnoreCase) ||
            className.Equals("Extension", StringComparison.OrdinalIgnoreCase))
            return DriverVersionRelation.NotComparable;
        if (!Version.TryParse(version, out var available) || !Version.TryParse(device.Version, out var installed))
            return DriverVersionRelation.Unknown;
        if (DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var availableDate) &&
            DateOnly.TryParseExact(device.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var installedDate) &&
            availableDate != installedDate)
            return availableDate > installedDate ? DriverVersionRelation.Newer : DriverVersionRelation.Older;
        var compared = Normalize(available).CompareTo(Normalize(installed));
        return compared > 0 ? DriverVersionRelation.Newer : compared < 0 ? DriverVersionRelation.Older : DriverVersionRelation.Current;
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build), Math.Max(0, version.Revision));

    private readonly record struct PendingFamily(string Name, string Devices, string Channel);

    /// <summary>Selects the latest listed version after checking the target and connected devices.</summary>
    internal static (DriverUpdateMatch[] Updates, int EligibleOffers) PendingCandidates(
        IEnumerable<DriverUpdate> candidates, DriverInventory inventory, CancellationToken ct)
    {
        var eligible = new List<(DriverUpdateMatch Match, PendingFamily Family, string VersionText, Version? Version)>();
        var latest = new Dictionary<PendingFamily, Version>();
        foreach (var update in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (update.Catalog is not { Verification: DriverVerification.Metadata or DriverVerification.LicenseRequired } catalog)
                continue;

            var match = Evaluate(update, inventory);
            if (match.Applicability == DriverApplicability.Incompatible) continue;
            if (match.Devices.Count == 0)
            {
                // Only system BIOS notices can rely on a model alone. Never ignore a declared device ID.
                if (update.HardwareId.Length > 0 || catalog.ListedHardwareIds.Length > 0 ||
                    catalog.Payloads.Length > 0 || string.IsNullOrWhiteSpace(catalog.Target.Oem) ||
                    string.IsNullOrWhiteSpace(catalog.Target.Model) ||
                    !Regex.IsMatch($"{catalog.Family} {update.Title}", @"\bBIOS\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    continue;
            }

            var versionText = (update.Version.Length > 0 ? update.Version : catalog.PackageVersion).Trim();
            var name = update.Title.Trim();
            // Legacy Catalog rows use "Publisher - Class - Version" and sometimes report "n/a".
            if (catalog.References.Any(reference => reference.Source == DriverSources.MicrosoftCatalog))
            {
                var parts = name.Split(" - ", StringSplitOptions.TrimEntries);
                if (parts.Length == 3 && parts[0].Length > 0 && parts[1].Length > 0 &&
                    Version.TryParse(parts[2], out _) && (versionText.Length == 0 ||
                    versionText.Equals("n/a", StringComparison.OrdinalIgnoreCase) || versionText == parts[2]))
                {
                    name = $"{parts[0]} {parts[1]} Driver Update";
                    versionText = parts[2];
                    match = match with { Update = match.Update with { Catalog = catalog with { PackageVersion = versionText } } };
                }
            }
            var version = Version.TryParse(versionText, out var parsed) ? Normalize(parsed) : null;
            // Only compare UEFI device driver versions, never an OEM BIOS label or an unrelated package version.
            if (version is not null && match.Devices.Count > 0 &&
                catalog.References.Any(reference => reference.Source == DriverSources.MicrosoftCatalog) &&
                catalog.ListedHardwareIds.Any(id => id.StartsWith(@"UEFI\RES_", StringComparison.OrdinalIgnoreCase)) &&
                match.Devices.All(device => device.ClassName.Equals("Firmware", StringComparison.OrdinalIgnoreCase) &&
                    Version.TryParse(device.Version, out var installed) && Normalize(installed) >= version))
                continue;
            // Microsoft embeds the release in titles such as "Intel net Driver Update (24.80.0.2)".
            if (versionText.Length > 0 && name.EndsWith($"({versionText})", StringComparison.OrdinalIgnoreCase))
                name = name[..^(versionText.Length + 2)].TrimEnd();
            else if (versionText.Length > 0 && name.EndsWith($" {versionText}", StringComparison.OrdinalIgnoreCase))
                name = name[..^versionText.Length].TrimEnd();
            var devices = string.Join('\n', match.Devices.Select(device => device.InstanceId));
            // NVIDIA appends the changing release series to the stable channel name.
            var channel = catalog.References.Any(reference => reference.Source == DriverSources.Nvidia)
                ? catalog.Branch.Split(" · ", 2)[0] : "";
            var family = new PendingFamily(name.ToUpperInvariant(), devices, channel);
            eligible.Add((match, family, versionText, version));
            if (version is not null && version > latest.GetValueOrDefault(family)) latest[family] = version;
        }

        var updates = new List<DriverUpdateMatch>();
        var listings = new Dictionary<(PendingFamily Family, string Version, long Size, string Files), int>();
        foreach (var (match, family, versionText, version) in eligible)
        {
            ct.ThrowIfCancellationRequested();
            if (version is not null && version < latest[family]) continue;
            var update = match.Update;
            var catalog = update.Catalog!;
            var size = update.SizeBytes.GetValueOrDefault();
            var known = size > 0 && versionText.Length > 0;
            // If size is unavailable, retain the exact Microsoft file comparison.
            var compareFiles = !known && catalog is { Verification: DriverVerification.Metadata, LicenseRequired: false,
                References.Length: > 0, Payloads.Length: > 0 } &&
                catalog.References.All(reference => reference.Source == DriverSources.MicrosoftCatalog);
            if (known || compareFiles)
            {
                var files = compareFiles ? string.Join('\n', catalog.Payloads.Select(PublishedFileKey).Order(StringComparer.Ordinal)) : "";
                var key = (family, version?.ToString() ?? versionText, size, files);
                if (listings.TryGetValue(key, out var index))
                {
                    var existing = updates[index];
                    var original = existing.Update.Catalog!;
                    var merged = original with { References = [.. original.References, .. catalog.References] };
                    updates[index] = existing with { Update = existing.Update with { Catalog = merged } };
                    continue;
                }
                listings.Add(key, updates.Count);
            }
            updates.Add(match);
        }
        return (updates.ToArray(), eligible.Count);
    }

    private static string PublishedFileKey(DriverPayload payload) =>
        payload.Url.AbsoluteUri + " " + string.Join(' ', payload.Hashes.Select(hash => $"{hash.Algorithm}:{hash.Value}")
            .Order(StringComparer.Ordinal));

    /// <summary>Recommends the best proven upgrade per device and distribution under the selected certification policy.</summary>
    public static (DriverUpdateMatch[] Updates, int Excluded) ClassifyCandidates(
        IEnumerable<DriverUpdate> candidates, DriverInventory inventory, DriverScanOptions options, CancellationToken ct)
    {
        var matches = Deduplicate(candidates).Select(update =>
        {
            ct.ThrowIfCancellationRequested();
            return Evaluate(update, inventory);
        }).ToArray();
        var assignments = matches.SelectMany((match, index) => UpgradeComparisons(match, options.OnlyWhqlUpdates)
            .Select(item => (Index: index, Match: item, Catalog: match.Update.Catalog!)));
        var winners = assignments.GroupBy(entry => (entry.Match.Device.InstanceId.ToUpperInvariant(),
                entry.Match.Component.Provider.ToUpperInvariant(), DistributionBranch(entry.Catalog),
                entry.Catalog.Target.Oem.ToUpperInvariant(), entry.Catalog.Target.Model.ToUpperInvariant()))
            .Select(group => group.OrderByDescending(entry => Preference(entry.Match))
                .ThenByDescending(entry => entry.Match.Component.Certification)
                .ThenByDescending(entry => entry.Catalog.OemRecommended)
                .ThenByDescending(entry => matches[entry.Index].Applicability == DriverApplicability.WindowsUpdate)
                .First())
            .ToLookup(entry => entry.Index, entry => entry.Match);
        var updates = winners.OrderBy(group => group.Key).Select(group =>
        {
            var match = matches[group.Key];
            var comparisons = group.Select(item => item with { NewestFound = true }).ToArray();
            var versions = comparisons.Select(item => item.Version).Distinct().ToArray();
            return match with
            {
                Devices = comparisons.Select(item => item.Device).Distinct().ToArray(),
                Comparisons = comparisons,
                Update = match.Update with
                {
                    Version = versions.Length == 1 ? versions[0] : "",
                    Certification = comparisons.All(item => item.Component.Certification == DriverCertification.Whql)
                        ? DriverCertification.Whql : DriverCertification.Unverified
                }
            };
        }).ToArray();
        ct.ThrowIfCancellationRequested();
        return (updates, matches.Length - updates.Length);
    }

    // Windows Update and the Microsoft Catalog can deliver the same release to the same device.
    private static string DistributionBranch(DriverCatalogRecord catalog) =>
        catalog.References.Any(reference => reference.Source == DriverSources.WindowsUpdate) ||
        catalog.Branch.Length == 0 && catalog.References.Any(reference => reference.Source == DriverSources.MicrosoftCatalog)
            ? "WINDOWS UPDATE" : catalog.Branch.ToUpperInvariant();

    // Evaluate the strongest signed INF within a package before comparing it with the installed driver.
    private static IEnumerable<DriverDeviceMatch> UpgradeComparisons(DriverUpdateMatch match, bool onlyWhql)
    {
        if (match.Update.Catalog?.Verification != DriverVerification.Verified) return [];
        return match.Comparisons.Where(item => item.Component.SignatureValid && !item.LessSpecificIdentifier &&
                item.Component.ClassName.Equals(item.Device.ClassName, StringComparison.OrdinalIgnoreCase))
            .GroupBy(item => item.Device.InstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.MaxBy(Preference)!)
            .Where(item => item.VersionRelation == DriverVersionRelation.Newer &&
                (!onlyWhql || item.Component.Certification == DriverCertification.Whql));
    }

    private static (int, int, int, (DateOnly, Version?)) Preference(DriverDeviceMatch match) =>
        (-(int)match.InfIdentifier.Kind, -(int)match.DeviceIdentifier.Kind, -match.DeviceIdentifier.Order,
            ReleasePreference(match.Date, match.Version));

    private static (DateOnly Date, Version? Version) ReleasePreference(string date, string version) =>
        (DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) ? parsedDate : default,
            Version.TryParse(version, out var parsedVersion) ? Normalize(parsedVersion) : null);

    /// <summary>Uses complete verified payload identity and retains distribution alternatives with different constraints.</summary>
    public static IReadOnlyList<DriverUpdate> Deduplicate(IEnumerable<DriverUpdate> updates)
    {
        var result = new List<DriverUpdate>();
        var records = new HashSet<(DriverSources, string, string)>();
        var packages = new Dictionary<(string, string, DriverTarget, string, string, bool), int>();
        foreach (var update in updates)
        {
            var catalog = update.Catalog;
            if (catalog is null) { result.Add(update); continue; }
            var refs = catalog.References;
            var hasNewReference = false;
            foreach (var reference in refs)
                hasNewReference |= records.Add((reference.Source, reference.Id.ToUpperInvariant(), reference.Revision));
            if (!hasNewReference) continue;
            if (catalog.ContentSha256.Length == 0 || catalog.Verification != DriverVerification.Verified)
            { result.Add(update); continue; }
            var key = (string.Join(",", catalog.ContentSha256), catalog.Branch, catalog.Target,
                string.Join(",", catalog.ListedHardwareIds.Select(id => id.ToUpperInvariant()).Distinct().Order(StringComparer.Ordinal)),
                string.Join("\n", catalog.DeclaredPrerequisites), catalog.LicenseRequired);
            if (packages.TryGetValue(key, out var index))
            {
                var existing = result[index];
                var original = existing.Catalog!;
                result[index] = existing with { Catalog = original with { References = [.. original.References, .. refs] } };
            }
            else
            {
                packages.Add(key, result.Count);
                result.Add(update);
            }
        }
        return result;
    }
}

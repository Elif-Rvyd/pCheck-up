using Ekspertiz.Domain.Enums;
using Ekspertiz.Domain.Models;

namespace Ekspertiz.Domain.Rules;

public sealed record AmbiguousDeviceMatchCandidate(
    string CurrentDeviceId,
    string CurrentDisplayTitle,
    string PreviousDeviceId,
    string PreviousSummary);

public sealed record InventoryReconciliationResult(
    List<HardwareDevice> Devices,
    List<AmbiguousDeviceMatchCandidate> AmbiguousMatches);

/// <summary>
/// A03 ve Kabul Senaryosu:
/// - Aynı modelli aygıtlara ayırt edici etiket verir (#1, #2, Birincil, Harici vb.).
/// - Monitörlerin Windows sırası (DISPLAY1/DISPLAY2) değişse bile kalıcı EDID parmak iziyle doğru eşleştirir.
/// - Kalıcı kimliği belirsiz (seri no yok ve aynı modelden birden fazla var) ise bulguyu otomatik bağlamaz; kullanıcıya sorulmak üzere işaretler.
/// </summary>
public static class DeviceIdentityReconciliationRule
{
    public static void ApplyDisambiguatorLabels(IReadOnlyList<HardwareDevice> devices)
    {
        var connectedGroups = devices
            .GroupBy(d => $"{d.Category}|{d.Manufacturer.Trim().ToUpperInvariant()}|{d.Model.Trim().ToUpperInvariant()}")
            .ToList();

        foreach (var group in connectedGroups)
        {
            var items = group.ToList();
            if (items.Count == 1)
            {
                var single = items[0];
                if (single.Category == HardwareCategory.Display && single.DisplayInfo is not null)
                {
                    single.DisambiguatorLabel = single.DisplayInfo.IsPrimary ? "Birincil Ekran" : "Harici Ekran";
                }
                continue;
            }

            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Category == HardwareCategory.Display && item.DisplayInfo is not null)
                {
                    var role = item.DisplayInfo.IsPrimary ? "Birincil" : "İkincil";
                    var res = $"{item.DisplayInfo.WidthPx}x{item.DisplayInfo.HeightPx}";
                    item.DisambiguatorLabel = $"Ekran #{i + 1} ({role}, {res})";
                }
                else if (!string.IsNullOrWhiteSpace(item.CapacityOrSpec))
                {
                    item.DisambiguatorLabel = $"Birim #{i + 1} ({item.CapacityOrSpec})";
                }
                else
                {
                    item.DisambiguatorLabel = $"Birim #{i + 1}";
                }
            }
        }
    }

    public static InventoryReconciliationResult ReconcileWithExistingSession(
        InspectionSession session,
        IReadOnlyList<HardwareDevice> scannedDevices)
    {
        var previousDevices = session.Devices.ToList();
        var resultDevices = new List<HardwareDevice>();
        var ambiguousCandidates = new List<AmbiguousDeviceMatchCandidate>();
        var matchedPreviousIds = new HashSet<string>();

        // Aynı imza grubunda birden fazla taranan cihaz var mı kontrolü
        var scannedSignatureCounts = scannedDevices
            .GroupBy(d => d.Identity.SignatureGroupKey)
            .ToDictionary(g => g.Key, g => g.Count());

        foreach (var scanned in scannedDevices)
        {
            HardwareDevice? exactMatch = null;

            if (scanned.Identity.Confidence == IdentityConfidence.Definite)
            {
                exactMatch = previousDevices.FirstOrDefault(p =>
                    !matchedPreviousIds.Contains(p.DeviceId) &&
                    p.Category == scanned.Category &&
                    p.Identity.Confidence == IdentityConfidence.Definite &&
                    string.Equals(p.Identity.FingerprintKey, scanned.Identity.FingerprintKey, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                // Belirsiz kimlik (ör. seri numarasız monitör):
                // Eğer bu modelden sistemde yalnızca 1 adet varsa ve önceki kayıtta da 1 adet varsa ve sıra/konum değişmemişse eşleşebilir;
                // ancak aynı modelden birden fazla varsa VEYA ekran sırası/adresi değişmişse OTOMATİK BAĞLAMA YAPMA!
                var matchingPreviousGroup = previousDevices
                    .Where(p => !matchedPreviousIds.Contains(p.DeviceId) &&
                                p.Category == scanned.Category &&
                                string.Equals(p.Identity.SignatureGroupKey, scanned.Identity.SignatureGroupKey, StringComparison.OrdinalIgnoreCase))
                    .ToList();

                var scannedGroupCount = scannedSignatureCounts.GetValueOrDefault(scanned.Identity.SignatureGroupKey, 1);

                var hasPreviousAttempts = matchingPreviousGroup.Any(p =>
                    session.Attempts.Any(a => a.DeviceId == p.DeviceId && a.ExecutionState == AttemptExecutionState.Completed));

                if (matchingPreviousGroup.Count == 1 && scannedGroupCount == 1)
                {
                    var candidate = matchingPreviousGroup[0];
                    var displayOrderChanged = scanned.Category == HardwareCategory.Display &&
                                              candidate.DisplayInfo is not null &&
                                              scanned.DisplayInfo is not null &&
                                              !string.Equals(candidate.DisplayInfo.WindowsDeviceName, scanned.DisplayInfo.WindowsDeviceName, StringComparison.OrdinalIgnoreCase);

                    if (displayOrderChanged && hasPreviousAttempts)
                    {
                        // Sıra değişmiş ve kimlik belirsiz: kullanıcıya sor
                        scanned.TestStatus = DeviceTestStatus.AmbiguousPendingConfirmation;
                        scanned.PendingAmbiguousSourceDeviceId = candidate.DeviceId;
                        ambiguousCandidates.Add(new AmbiguousDeviceMatchCandidate(
                            scanned.DeviceId,
                            scanned.DisplayTitle,
                            candidate.DeviceId,
                            $"{candidate.DisplayTitle} (Önceki kayıtta tamamlanmış test var)"));
                    }
                    else
                    {
                        exactMatch = candidate;
                    }
                }
                else if (matchingPreviousGroup.Count > 0 && hasPreviousAttempts)
                {
                    foreach (var testedPrev in matchingPreviousGroup.Where(p =>
                                 session.Attempts.Any(a => a.DeviceId == p.DeviceId && a.ExecutionState == AttemptExecutionState.Completed)))
                    {
                        scanned.TestStatus = DeviceTestStatus.AmbiguousPendingConfirmation;
                        scanned.PendingAmbiguousSourceDeviceId ??= testedPrev.DeviceId;
                        ambiguousCandidates.Add(new AmbiguousDeviceMatchCandidate(
                            scanned.DeviceId,
                            scanned.DisplayTitle,
                            testedPrev.DeviceId,
                            $"{testedPrev.DisplayTitle} (Kimlik belirsiz - kullanıcı doğrulaması gerekli)"));
                    }
                }
            }

            if (exactMatch is not null)
            {
                matchedPreviousIds.Add(exactMatch.DeviceId);
                // Mevcut DeviceId korunur; böylece oturumdaki bulgular doğru fiziksel ekranda/parçada kalır (monitör sırası değişmiş olsa bile!)
                exactMatch.Manufacturer = scanned.Manufacturer;
                exactMatch.Model = scanned.Model;
                exactMatch.CapacityOrSpec = scanned.CapacityOrSpec;
                exactMatch.ConnectionInterface = scanned.ConnectionInterface;
                exactMatch.MissingDataReason = scanned.MissingDataReason;
                exactMatch.ConnectionStatus = DeviceConnectionStatus.Connected;
                exactMatch.DisplayInfo = scanned.DisplayInfo;
                exactMatch.PendingAmbiguousSourceDeviceId = null;

                foreach (var kv in scanned.Properties)
                {
                    exactMatch.Properties[kv.Key] = kv.Value;
                }

                UpdateDeviceTestStatusFromAttempts(exactMatch, session.Attempts);
                resultDevices.Add(exactMatch);
            }
            else
            {
                resultDevices.Add(scanned);
            }
        }

        // Çıkarılmış (artık bağlı olmayan) önceki aygıtları listede "Bağlantı Kesildi" olarak koru
        foreach (var prev in previousDevices.Where(p => !matchedPreviousIds.Contains(p.DeviceId)))
        {
            // Eğer belirsiz eşleşme adayı olarak bekliyorsa da çıkarılmış fiziksel kaydı koru ki kullanıcı bağlayabilsin
            prev.ConnectionStatus = DeviceConnectionStatus.Disconnected;
            resultDevices.Add(prev);
        }

        ApplyDisambiguatorLabels(resultDevices.Where(d => d.ConnectionStatus == DeviceConnectionStatus.Connected).ToList());
        return new InventoryReconciliationResult(resultDevices, ambiguousCandidates);
    }

    public static void UpdateDeviceTestStatusFromAttempts(
        HardwareDevice device,
        IReadOnlyList<DiagnosticAttempt> attempts)
    {
        var deviceAttempts = attempts
            .Where(a => a.DeviceId == device.DeviceId)
            .OrderByDescending(a => a.StartedAtUtc)
            .ToList();

        var latestCompleted = deviceAttempts.FirstOrDefault(a => a.ExecutionState == AttemptExecutionState.Completed);
        if (latestCompleted is not null)
        {
            device.TestStatus = latestCompleted.DisplayPointFindings.Count > 0 ||
                                latestCompleted.Outcome == FindingOutcome.ObservationNoted ||
                                latestCompleted.Outcome == FindingOutcome.Warning ||
                                latestCompleted.Outcome == FindingOutcome.Issue
                ? DeviceTestStatus.TestedWithObservations
                : DeviceTestStatus.TestedPass;
            return;
        }

        if (deviceAttempts.Any(a =>
                a.ExecutionState == AttemptExecutionState.InterruptedByHardwareChange ||
                a.ExecutionState == AttemptExecutionState.Cancelled))
        {
            device.TestStatus = DeviceTestStatus.Interrupted;
            return;
        }

        if (device.TestStatus != DeviceTestStatus.AmbiguousPendingConfirmation)
        {
            device.TestStatus = DeviceTestStatus.Untested;
        }
    }
}

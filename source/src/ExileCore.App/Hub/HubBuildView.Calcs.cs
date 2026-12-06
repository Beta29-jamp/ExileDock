using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public partial class HubBuildView
{
    private sealed record CalcsCacheEntry(string Key, string Xml, string Raw, CalculationSnapshot Snapshot);
    private readonly LinkedList<CalcsCacheEntry> _calcsCache = new();
    private CalcsCacheEntry? _activeCalcs;
    private CancellationTokenSource? _calcsRequest;
    private CalcsContext _calcsContext = new();
    private long _calcsHits, _calcsMisses, _calcsProcesses;
    private string? _calcsError;

    private void WireCalcs()
    {
        CalcsPanel.ContextChanged += context =>
        {
            _calcsContext = context;
            _ = RefreshCalcsAsync();
        };
        CalcsPanel.Navigate += NavigateCalcsSource;
        CalcsPanel.IsSourceNavigable = source => ResolveCalcsSource(source) is not null;
        CalcsPanel.SaveTrace += SaveCalcsTrace;
        CalcsPanel.IsVisibleChanged += (_, _) =>
        {
            if (!CalcsPanel.IsVisible) StopCalcs();
            else Dispatcher.InvokeAsync(() =>
            {
                if (_calcsRequest is null && CalcsPanel.Snapshot is null) _ = RefreshCalcsAsync();
            }, DispatcherPriority.Loaded);
        };
    }

    private void StopCalcs()
    {
        _calcsRequest?.Cancel();
        _calcsRequest = null;
    }

    private void InvalidateCalcs(bool resetContext = false)
    {
        StopCalcs();
        _activeCalcs = null;
        _calcsError = null;
        if (resetContext)
        {
            _calcsContext = new();
            _calcsCache.Clear();
        }
        CalcsPanel.Pending("Ожидание актуального снимка билда…");
    }

    private async Task RefreshCalcsAsync()
    {
        if (CalcsTab.IsChecked != true || !CalcsPanel.IsVisible) return;
        StopCalcs();
        if (_current is null || string.IsNullOrWhiteSpace(_current.ClassName))
        {
            CalcsPanel.Pending("Выберите класс или импортируйте билд PoB2.");
            return;
        }
        if (!_pobRuntime.IsAvailable)
        {
            CalcsPanel.Pending("PoB2 Runtime недоступен.");
            return;
        }
        if (_calculation is not null || _lastTrace is not { Error: null } source)
        {
            CalcsPanel.Pending(_lastTrace?.Error is { } error ? "Ошибка расчёта PoB2 · " + error : "Ожидание актуального снимка билда…");
            return;
        }

        var context = _calcsContext;
        var key = source.XmlHash + ":" + context;
        if (_calcsCache.FirstOrDefault(e => e.Key == key) is { } cached)
        {
            _calcsHits++;
            _calcsCache.Remove(cached);
            _calcsCache.AddFirst(cached);
            Show(cached with { Snapshot = cached.Snapshot with { BuildRevision = source.Revision } });
            return;
        }

        _calcsMisses++;
        CalcsPanel.Pending("PoB2 подготавливает расчёты и источники…");
        using var request = new CancellationTokenSource();
        _calcsRequest = request;
        var token = request.Token;
        var requestId = Guid.NewGuid().ToString("N");
        try
        {
            await Task.Delay(100, token);
            var prepared = await Task.Run(() =>
            {
                var xml = context.Apply(source.Xml);
                var config = XElement.Parse(xml).Element("Config")?.ToString(SaveOptions.DisableFormatting) ?? "";
                return (Xml: xml, Hash: StableHash(xml), Config: StableHash(config));
            }, token);
            var result = await _pobRuntime.CalculateCalcsAsync(prepared.Xml, token, () => Interlocked.Increment(ref _calcsProcesses));
            if (token.IsCancellationRequested || !CalcsPanel.IsVisible || _lastTrace?.Revision != source.Revision) return;
            var snapshot = new CalculationSnapshot(source.Revision, requestId, prepared.Hash, prepared.Config, result.Result,
                result.ElapsedMs, result.SerializationMs, Encoding.UTF8.GetByteCount(result.RawJson), result.PeakWorkingSetBytes, result.CpuMs);
            var entry = new CalcsCacheEntry(key, prepared.Xml, result.RawJson, snapshot);
            if (snapshot.PayloadBytes <= 4 * 1024 * 1024)
            {
                _calcsCache.AddFirst(entry);
                while (_calcsCache.Count > 5 || _calcsCache.Sum(e => e.Snapshot.PayloadBytes) > 12 * 1024 * 1024)
                    _calcsCache.RemoveLast();
            }
            Show(entry);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            _calcsError = ex.Message;
            _activeCalcs = null;
            CalcsPanel.Pending("Ошибка детализации PoB2 · " + ex.Message);
            AppPaths.Log("pob2 calcs: " + ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_calcsRequest, request)) _calcsRequest = null;
        }

        void Show(CalcsCacheEntry entry)
        {
            _activeCalcs = entry;
            _calcsError = null;
            CalcsPanel.Apply(entry.Snapshot, context, _calcsHits, _calcsMisses, _calcsProcesses);
        }
    }

    private static string StableHash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private object? ResolveCalcsSource(CalcsDetailRow source)
    {
        if (_current is not { } build || _activeCalcs is not { } entry) return null;
        if (source.NodeId is int nodeId)
        {
            return build.CurrentPassiveSpec.TreeVersion == PassiveAttributes.TreeVersion &&
                _treeData?.Nodes.ContainsKey(nodeId.ToString(CultureInfo.InvariantCulture)) == true ? nodeId : null;
        }
        else if (source.ItemId is int itemId)
        {
            var xml = XElement.Parse(entry.Xml);
            var items = xml.Element("Items");
            var active = (string?)items?.Attribute("activeItemSet");
            var sourceSlots = items?.Elements("ItemSet").FirstOrDefault(s => (string?)s.Attribute("id") == active)
                ?.Elements("Slot").Where(s => PobOffence.Number(s, "itemId", -1) == itemId)
                .Select(s => (string?)s.Attribute("name") ?? "").ToList() ?? [];
            var slot = source.Slot is { } explicitSlot && sourceSlots.Contains(explicitSlot) ? explicitSlot :
                sourceSlots.Count == 1 ? sourceSlots[0] : null;
            var key = slot is null ? "" : HubPob.MapSlot(slot);
            if (key.Length == 0 || slot?.EndsWith(" Swap", StringComparison.Ordinal) == true && build.ActiveGearSet != 2 ||
                slot is "Weapon 1" or "Weapon 2" && build.ActiveGearSet != 1) return null;
            return key;
        }
        else if (source.SourceId is { } id && id.StartsWith("Skill:", StringComparison.Ordinal))
        {
            var skillId = id["Skill:".Length..];
            var matches = build.Skills.Where(g => PobOffence.Group(g).Elements("Gem").Any(gem =>
                (string?)gem.Attribute("skillId") == skillId)).Take(2).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }
        return null;
    }

    private void NavigateCalcsSource(CalcsDetailRow source)
    {
        switch (ResolveCalcsSource(source))
        {
            case int node:
                PassivesTab.IsChecked = true;
                TreeView.NavigateToNode(node);
                break;
            case string slot:
                GearTab.IsChecked = true;
                GearPanel.FocusSlot(slot);
                break;
            case HubSkillGroup group:
                SkillsTab.IsChecked = true;
                Dispatcher.InvokeAsync(() =>
                {
                    SkillList.UpdateLayout();
                    if (SkillList.ItemContainerGenerator.ContainerFromItem(group) is FrameworkElement row) row.BringIntoView();
                }, DispatcherPriority.Loaded);
                break;
        }
    }

    private void SaveCalcsTrace()
    {
        if (_activeCalcs is not { } trace && _calcsError is null) return;
        var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "JSON (*.json)|*.json", FileName = "ExileDock-Calcs-diagnostics.json" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (_activeCalcs is not { } entry)
            {
                File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(new { Error = _calcsError }));
                return;
            }
            var xml = XElement.Parse(entry.Xml);
            xml.Elements("Import").Remove();
            xml.Elements("Notes").Remove();
            xml.Element("Build")?.Attribute("name")?.Remove();
            foreach (var attr in xml.Descendants().Attributes().Where(a => a.Name.LocalName is "accountName" or "characterName" or "accountToken"))
                attr.Remove();
            using var raw = JsonDocument.Parse(entry.Raw);
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(new { Xml = xml.ToString(), Redacted = true,
                Raw = raw.RootElement, entry.Snapshot, Error = _calcsError }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { ExileCore.App.Services.Dialogs.Show(ex.Message, "ExileDock"); }
    }
}

using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using ExileCore.Core;

namespace ExileCore.App.Hub;

public partial class SmartTradeView
{
    private const int MaximumCandidates = 40;
    internal IReadOnlyCollection<SmartTradeEvaluation> Evaluated => _evaluated.Values;
    internal IReadOnlyList<(string League, SmartTradeListing Listing)> Queued =>
        _queue.Select(item => (item.League, item.Listing)).ToArray();
    internal IReadOnlyList<SmartTradeRate> Rates => _rates.ToArray();
    internal string LeagueName => League.Text.Trim();

    /// <summary>One rate store for Smart Trade and the gear optimizer.</summary>
    internal void SetRate(string league, string currency, decimal rate)
    {
        _rates.RemoveAll(old => SameLeague(old.League, league) && old.Currency == currency);
        _rates.Insert(0, new(league, currency, rate, DateTimeOffset.UtcNow, "ручной ввод"));
        SmartTradeJournal.Write(Data("rates"), _rates);
        if (_lastQuery is { } query)
            foreach (var old in _evaluated.Values.ToArray())
                _evaluated[old.Listing.Raw] = SmartTradeAnalysis.Constrain(query, old.Listing, old.Comparison, _rates);
        RefreshRows();
    }

    internal void AddCandidate(string text, SmartTradePrice? price = null, string? link = null)
    {
        var league = ReadQuery().League;
        var item = _clipboard.Import(text, price, link);
        var index = _queue.FindIndex(q => SameLeague(q.League, league) && q.Listing.Raw == item.Raw);
        if (index < 0)
        {
            if (_queue.Count >= MaximumCandidates) throw new InvalidOperationException($"Лимит очереди: {MaximumCandidates} предметов.");
            _queue.Add(new(league, item));
        }
        else
        {
            _queue[index] = new(league, item);
            if (_lastQuery is { } query && SameLeague(query.League, league) && _evaluated.TryGetValue(item.Raw, out var old))
                _evaluated[item.Raw] = SmartTradeAnalysis.Constrain(query, item, old.Comparison, _rates);
        }
        _message = $"{item.Name} добавлен.";
        RefreshRows();
    }

    internal async Task EvaluateAsync()
    {
        if (_basis is not { } basis || _analysis is not { } analysis)
        {
            _message = "Дождитесь расчёта билда в PoB2.";
            RefreshRows();
            return;
        }
        var query = ReadQuery();
        if (query != _lastQuery)
        {
            InvalidateResults();
            _lastQuery = query;
            Remember(query, null);
        }
        using var request = Begin();
        var revision = _revision;
        _failed.Clear();
        var remaining = _queue.Where(q => SameLeague(q.League, query.League) &&
            !_evaluated.ContainsKey(q.Listing.Raw)).ToArray();
        var rates = _rates.ToArray();
        try
        {
            foreach (var pending in remaining)
            {
                request.Token.ThrowIfCancellationRequested();
                _message = "PoB2 рассчитывает " + pending.Listing.Name + "…";
                RefreshRows();
                try
                {
                    var value = await analysis.EvaluateAsync(basis, query, pending.Listing, rates, request.Token);
                    if (!IsCurrent(request, revision)) break;
                    var current = _queue.FirstOrDefault(q => SameLeague(q.League, query.League) &&
                        q.Listing.Raw == pending.Listing.Raw);
                    if (current is not null)
                        _evaluated[pending.Listing.Raw] = SmartTradeAnalysis.Constrain(query, current.Listing, value.Comparison, _rates);
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    if (!IsCurrent(request, revision)) break;
                    _failed[pending.Listing.Raw] = $"{pending.Listing.Name}: {ex.Message}";
                    _message = $"{pending.Listing.Name}: {ex.Message}";
                    RefreshRows();
                }
            }
            if (IsCurrent(request, revision))
                _message = _failed.Count == 0 ? "Расчёт очереди завершён." : $"Расчёт завершён. Ошибок PoB2: {_failed.Count}. {_message}";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (ReferenceEquals(_active, request) && revision == _revision)
                _message = "Расчёт остановлен. Подтверждённые результаты доступны.";
        }
        finally { Finish(request); }
    }

    private async void Evaluate_Click(object sender, RoutedEventArgs e)
    {
        try { await EvaluateAsync(); } catch (Exception ex) { ShowError(ex); }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var amount = ReadDecimal(Price.Text, 0.000001m, 100_000_000, "цена");
            if (amount is not null && string.IsNullOrWhiteSpace(Currency.Text))
                throw new FormatException("Укажите валюту цены продавца.");
            AddCandidate(ItemText.Text, amount is decimal a ? new(a, Currency.Text.Trim()) : null, ListingLink.Text);
            ItemText.Clear();
            Price.Clear();
            ListingLink.Clear();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Paste_Click(object sender, RoutedEventArgs e)
    {
        try { ItemText.Text = System.Windows.Clipboard.GetText(); } catch (Exception ex) { ShowError(ex); }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _queue.Clear();
        InvalidateResults();
        RefreshRows();
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => Stop();

    private void Search_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var query = ReadQuery();
            if (string.IsNullOrWhiteSpace(Filters.Text)) Filters.Text = BrowserSmartTradeProvider.Describe(query, []);
            Remember(query, null);
            Open(BrowserSmartTradeProvider.Search(query));
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Listing_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Selected is { } row) Open(row.Listing.OfficialLink ?? BrowserSmartTradeProvider.Search(ReadQuery().League));
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private static void Open(Uri uri)
    {
        if (ExileCore.Core.ExternalLinks.TryNormalize(uri.AbsoluteUri, out var safe))
            Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true });
    }

    private void CopyFilters_Click(object sender, RoutedEventArgs e) => Copy(Filters.Text);
    private void CopyItem_Click(object sender, RoutedEventArgs e) => Copy(Selected?.Listing.Raw);

    private void PriceItem_Click(object sender, RoutedEventArgs e) => Services.PriceCheckEntry.Open(Selected?.Listing.Raw);

    private void Copy(string? value)
    {
        try { if (!string.IsNullOrWhiteSpace(value)) System.Windows.Clipboard.SetText(value); }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Rate_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var query = ReadQuery();
            var key = SmartTradeCurrency.Key(Currency.Text);
            if (key.Length is < 1 or > 50 || key == "divine" ||
                ReadDecimal(Rate.Text, 0.00000001m, 1_000_000, "курс") is not decimal rate)
                throw new FormatException("Укажите валюту и курс. Для божественной сферы курс не нужен.");
            _rates.RemoveAll(old => SameLeague(old.League, query.League) && old.Currency == key);
            _rates.Insert(0, new(query.League, key, rate, DateTimeOffset.UtcNow, "ручной ввод"));
            SmartTradeJournal.Write(Data("rates"), _rates);
            if (_lastQuery == query)
                foreach (var old in _evaluated.Values.ToArray())
                    _evaluated[old.Listing.Raw] = SmartTradeAnalysis.Constrain(query, old.Listing, old.Comparison, _rates);
            _message = "Курс сохранён для " + query.League + ".";
            RefreshRows();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private async void Calcs_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || _service is not { } service) return;
        using var request = Begin();
        var revision = _revision;
        try
        {
            var details = await service.BreakdownAsync(row.Comparison, request.Token);
            if (IsCurrent(request, revision) && ReferenceEquals(Selected, row))
            {
                DetailExpander.IsExpanded = true;
                RawDetail.Text = string.Join("\n", details.Take(100).Select(detail =>
                    $"{detail.Label}: {detail.Before} → {detail.After} {detail.Sources}"));
                _message = $"Разница расчётов в панели деталей · строк: {details.Count}.";
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception ex) { ShowError(ex); }
        finally
        {
            if (ReferenceEquals(_active, request)) { _active = null; Status.Text = _message; }
        }
    }

    private void Equip_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row || _basis?.Hash != row.Comparison.Baseline.Hash) return;
        try
        {
            var query = ReadQuery();
            if (query != _lastQuery)
                throw new InvalidOperationException("Фильтры изменились. Повторите расчёт.");
            var eligible = SmartTradeAnalysis.Constrain(query, row.Listing, row.Comparison, _rates);
            if (!eligible.Eligible) { _message = eligible.Status; RefreshRows(); return; }
            Equip?.Invoke(row.Comparison with { Label = row.Listing.Name + " · " + query.Slot });
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Library_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        try
        {
            var file = Data("library");
            SmartTradeJournal.Write(file, SmartTradeJournal.Read<string>(file).Prepend(row.Listing.Raw).Distinct());
            UpdateLibrary();
            _message = "Предмет сохранён в локальную библиотеку.";
            RefreshRows();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void UpdateLibrary()
    {
        Library.DisplayMemberPath = nameof(Choice.Text);
        Library.SelectedValuePath = nameof(Choice.Id);
        Library.ItemsSource = SmartTradeJournal.Read<string>(Data("library"))
            .Select(raw => new Choice(raw, ItemParser.Parse(raw).Name)).ToArray();
    }

    private void ReadLibrary_Click(object sender, RoutedEventArgs e)
    {
        if (Library.SelectedValue is string raw) ItemText.Text = raw;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var query = ReadQuery();
            Remember(query, $"{query.League} · {query.Slot} · {query.Mode}");
            _message = "Поиск сохранён.";
            RefreshRows();
        }
        catch (Exception ex) { ShowError(ex); }
    }

    private void Remember(SmartTradeRequest query, string? label)
    {
        _history.RemoveAll(old => old.Request == query && (old.Label is null) == (label is null));
        _history.Insert(0, new(query, DateTimeOffset.Now, label));
        if (_history.Count > 30) _history.RemoveRange(30, _history.Count - 30);
        SmartTradeJournal.Write(Data("history"), _history);
        UpdateHistory();
    }

    private void UpdateHistory()
    {
        Recent.ItemsSource = _history.Select(entry => new { entry.Request,
            Name = entry.Label ?? $"{entry.Created.ToLocalTime():g} · {entry.Request.Slot}" }).ToArray();
        Recent.DisplayMemberPath = "Name";
        Recent.SelectedValuePath = "Request";
    }

    private void Recent_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || Recent.SelectedValue is not SmartTradeRequest query) return;
        League.Text = query.League;
        Slot.SelectedValue = query.Slot;
        Mode.SelectedValue = query.Mode.ToString();
        Objective.SelectedValue = query.Objective;
        BaseTypeField.Text = query.BaseType ?? "";
        Budget.Text = query.MaxDivine?.ToString() ?? "";
        Resistance.Text = query.MinResistance?.ToString() ?? "";
        Rarity.SelectedValue = query.Rarity ?? "";
        ItemLevel.Text = query.ItemLevel?.ToString() ?? "";
        KeepEhp.IsChecked = query.KeepEhp;
        MinEhp.Text = query.Limits?.Ehp?.ToString() ?? "";
        MinLife.Text = query.Limits?.Life?.ToString() ?? "";
        MinShield.Text = query.Limits?.EnergyShield?.ToString() ?? "";
        MinChaos.Text = query.Limits?.ChaosResist?.ToString() ?? "";
        var w = query.Weights ?? new();
        WeightsField.Text = $"{w.Damage} {w.Defence} {w.Life} {w.Shield} {w.Resists} {w.MaximumHit} {w.Price}";
        Filters.Text = BrowserSmartTradeProvider.Describe(query, []);
        InvalidateResults();
        RefreshRows();
    }

    private static bool SameLeague(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}

using ArcGIS.Desktop.Framework;
using ArcGIS.Desktop.Framework.Contracts;
using GoBase.Models;
using GoBase.Pages.Base;
using GoBase.Pages.Catalog;
using GoBase.Services;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;

namespace GoBase.Pages.Chat
{
    // The Ask page: questions about the knowledge base, answered by GoBase-Web's chat
    // (POST /api/chat/sessions/{id}/turns). The answer streams in. When it ends, the counts it gives
    // can be put on the map, and the assets it cites are listed with the catalog's own actions.
    internal class ChatViewModel : PageViewModelBase
    {
        private const string CutOff = "The answer was cut off.";

        private readonly GoBaseApiClient _api = new(ApiClient.Instance);

        // The client names a session: a fresh id starts a new one on the server.
        private string _sessionId = Guid.NewGuid().ToString();
        private CancellationTokenSource _asking;

        public ObservableCollection<ChatTurnViewModel> Turns { get; } = new();

        // Shown before the first question. Each is answerable from what the catalog holds.
        public IReadOnlyList<SuggestionViewModel> Suggestions { get; }

        private string _question;
        public string Question
        {
            get => _question;
            set => SetProperty(ref _question, value);
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                SetProperty(ref _isBusy, value);
                NotifyPropertyChanged(nameof(IsIdle));
            }
        }

        public bool IsIdle => !IsBusy;
        public bool IsEmpty => Turns.Count == 0;
        public bool HasTurns => Turns.Count > 0;

        public ICommand AskCommand { get; }
        public ICommand StopCommand { get; }
        public ICommand NewChatCommand { get; }

        public ChatViewModel()
        {
            AskCommand = new RelayCommand(async () => await AskAsync(Question));
            StopCommand = new RelayCommand(() => _asking?.Cancel());
            NewChatCommand = new RelayCommand(NewChat);
            Suggestions = new[]
            {
                "How many schools are in this map view?",
                "Which hospitals are here, and how many?",
                "What data do you have about airports?",
            }.Select(text => new SuggestionViewModel(text, new RelayCommand(async () => await AskAsync(text)))).ToList();
        }

        private void NewChat()
        {
            _asking?.Cancel();
            _sessionId = Guid.NewGuid().ToString();
            Turns.Clear();
            TurnsChanged();
        }

        private void TurnsChanged()
        {
            NotifyPropertyChanged(nameof(IsEmpty));
            NotifyPropertyChanged(nameof(HasTurns));
        }

        // "Try again" on an answer that stopped: the same question, in that turn's place.
        private async Task RetryAsync(ChatTurnViewModel turn)
        {
            if (IsBusy)
                return;
            Turns.Remove(turn);
            await AskAsync(turn.Question);
        }

        private async Task AskAsync(string text)
        {
            var question = text?.Trim();
            if (IsBusy || string.IsNullOrEmpty(question))
                return;

            Question = "";
            ChatTurnViewModel turn = null;
            turn = new ChatTurnViewModel(question, _api, new RelayCommand(async () => await RetryAsync(turn)));
            Turns.Add(turn);
            TurnsChanged();

            IsBusy = true;
            var asking = _asking = new CancellationTokenSource();
            // Kept for the whole answer: "New chat" moves on to another session while this one ends.
            var sessionId = _sessionId;
            try
            {
                // "Here" in a question means what the map shows. Null when no map is open.
                var viewport = await MapExtent.GetCurrentAsync();
                turn.AskedOver(viewport);

                var ended = false;
                await foreach (var e in _api.AskAsync(sessionId, question, viewport, asking.Token))
                {
                    switch (e.GetProperty("event").GetString())
                    {
                        case "step":
                            turn.Working(ChatTurnViewModel.Text(e, "tool"));
                            break;
                        case "text":
                            turn.Append(e.GetProperty("delta").GetString());
                            break;
                        case "done":
                            turn.Finish(e.GetProperty("text").GetString(), e.GetProperty("references"));
                            ended = true;
                            break;
                        case "error":
                            turn.Stop(ChatTurnViewModel.Text(e, "message") ?? CutOff);
                            ended = true;
                            break;
                    }
                    if (ended)
                        break;
                }

                // A stream that ends with neither "done" nor "error" is not a whole answer.
                if (!ended)
                    turn.Stop(CutOff);
            }
            catch (OperationCanceledException)
            {
                turn.Stop(asking.IsCancellationRequested ? "The answer was stopped." : CutOff);
            }
            catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Forbidden)
            {
                turn.Stop("This server does not let the add-in ask yet. It needs a newer GoBase-Web.");
            }
            catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
            {
                turn.Stop("The server refused the API key. Log out and connect again.");
            }
            catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
            {
                turn.Stop("Ask is unavailable on this server right now.");
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"GoBase: asking failed: {ex.GetType().Name}: {ex.Message}");
                turn.Stop($"Could not get an answer: {ex.Message}");
            }
            finally
            {
                asking.Dispose();
                if (ReferenceEquals(_asking, asking))
                    _asking = null;
                IsBusy = false;
            }
        }
    }

    internal record SuggestionViewModel(string Text, ICommand AskCommand);

    // One question and its answer.
    internal class ChatTurnViewModel : PropertyChangedBase
    {
        // A citation as the agent writes it: [A1] for an asset, [P2] for a passage.
        private static readonly Regex Marker = new(@"\[([AP][1-9][0-9]{0,4})\]", RegexOptions.Compiled);

        private readonly GoBaseApiClient _api;
        private string _raw = "";

        public string Question { get; }
        public ObservableCollection<CitedAssetViewModel> Citations { get; } = new();
        public ObservableCollection<AnswerLayerViewModel> Layers { get; } = new();
        public ICommand RetryCommand { get; }
        public ICommand CopyCommand { get; }

        // Where "here" was when the question was asked, as a caption under it.
        private string _scope;
        public string Scope
        {
            get => _scope;
            private set => SetProperty(ref _scope, value);
        }

        // The answer so far, with [1], [2] citation marks and its Markdown; RichText draws it.
        private string _answer;
        public string Answer
        {
            get => _answer;
            private set => SetProperty(ref _answer, value);
        }

        // What the agent is doing, while it works. Null once the answer has ended.
        private string _activity = "THINKING";
        public string Activity
        {
            get => _activity;
            private set
            {
                SetProperty(ref _activity, value);
                NotifyPropertyChanged(nameof(IsWorking));
            }
        }

        public bool IsWorking => _activity != null;

        // Why the answer is not whole. Null for a whole answer.
        private string _problem;
        public string Problem
        {
            get => _problem;
            private set => SetProperty(ref _problem, value);
        }

        private bool _isWhole;
        public bool IsWhole
        {
            get => _isWhole;
            private set => SetProperty(ref _isWhole, value);
        }

        public bool HasCitations => Citations.Count > 0;
        public bool HasLayers => Layers.Count > 0;

        public ChatTurnViewModel(string question, GoBaseApiClient api, ICommand retryCommand)
        {
            Question = question;
            _api = api;
            RetryCommand = retryCommand;
            CopyCommand = new RelayCommand(() =>
            {
                try
                {
                    Clipboard.SetText(RichText.Plain(Answer));
                }
                catch (Exception)
                {
                    // Another program holds the clipboard. Nothing is lost; the user can try again.
                }
            });
        }

        public void AskedOver(GeoBox viewport) =>
            Scope = viewport == null
                ? "NO MAP OPEN"
                : $"MAP VIEW  {Lon(viewport.MinLon)} – {Lon(viewport.MaxLon)}  ·  {Lat(viewport.MinLat)} – {Lat(viewport.MaxLat)}";

        private static string Lon(double value) =>
            Math.Abs(value).ToString("0.00", CultureInfo.InvariantCulture) + (value < 0 ? "°W" : "°E");

        private static string Lat(double value) =>
            Math.Abs(value).ToString("0.00", CultureInfo.InvariantCulture) + (value < 0 ? "°S" : "°N");

        // A tool of the agent has started or ended. Once text is streaming, the text is the news.
        public void Working(string tool)
        {
            if (_raw.Length > 0)
                return;
            Activity = tool switch
            {
                "find_place" => "FINDING THE PLACE",
                "catalog_search" or "list_datasets" => "SEARCHING THE CATALOG",
                "describe_asset" => "READING THE LAYER'S DESCRIPTION",
                "vector_features" => "COUNTING FEATURES",
                "raster_clip" => "READING THE RASTER",
                "doc_search" or "doc_passages" or "doc_read" => "READING DOCUMENTS",
                _ => "LOOKING IN THE KNOWLEDGE BASE"
            };
        }

        public void Append(string delta)
        {
            _raw += delta;
            Activity = "WRITING";
            Answer = Render(_raw, out _);
        }

        // What streamed stays on screen, marked as not whole.
        public void Stop(string why)
        {
            Activity = null;
            Problem = why;
        }

        // "done" carries the whole answer again, checked by the agent: it replaces what streamed.
        public void Finish(string text, JsonElement references)
        {
            _raw = text ?? "";
            Answer = Render(_raw, out var order);
            Activity = null;
            IsWhole = true;

            // Where in each document the answer points: the pages of its cited passages. For a
            // recording a page is a second, counted from 1.
            var pages = new Dictionary<string, SortedSet<int>>();
            foreach (var reference in references.EnumerateArray())
            {
                if (Text(reference, "kind") != "passage" || !order.Contains(Text(reference, "handle"))
                    || Text(reference, "asset_id") is not { } id
                    || !reference.TryGetProperty("page", out var page) || !page.TryGetInt32(out var number))
                    continue;
                if (!pages.TryGetValue(id, out var set))
                    pages[id] = set = new SortedSet<int>();
                set.Add(number);
            }

            var cited = new List<CitedAssetViewModel>();
            foreach (var reference in references.EnumerateArray())
            {
                // The agent marks what the answer did not use in the end, such as a first count in
                // the wrong place.
                if (reference.TryGetProperty("cited", out var flag) && flag.ValueKind == JsonValueKind.False)
                    continue;

                var kind = Text(reference, "kind");
                var assetId = Text(reference, "asset_id");
                if (kind == "frame" || assetId == null)
                    continue;

                if (kind == "layer")
                {
                    Layers.Add(new AnswerLayerViewModel(reference, _api));
                    continue;
                }

                // One row per asset, however many of its passages are cited.
                var number = order.IndexOf(Text(reference, "handle")) + 1;
                if (number == 0 || cited.Any(c => c.Row.Asset.AssetId == assetId))
                    continue;

                var asset = new AssetItem
                {
                    AssetId = assetId,
                    Name = Text(reference, "name") ?? assetId,
                    DataType = Text(reference, "data_type"),
                };
                // A reference does not say whether the catalog has the PDF. Offer it; a missing one
                // answers 404 and the row says so.
                if (asset.IsDocument)
                    asset.Document = new DocumentInfo { Pdf = true };
                cited.Add(new CitedAssetViewModel(
                    number, new AssetRowViewModel(asset, _api), _api,
                    pages.TryGetValue(assetId, out var where) ? where : null));
            }

            foreach (var citation in cited.OrderBy(c => c.Number))
                Citations.Add(citation);
            NotifyPropertyChanged(nameof(HasCitations));
            NotifyPropertyChanged(nameof(HasLayers));
        }

        // [A1] markers become [1], [2]... in order of first citation.
        private static string Render(string raw, out List<string> order)
        {
            var handles = order = new List<string>();
            return Marker.Replace(raw, match =>
            {
                var handle = match.Groups[1].Value;
                var index = handles.IndexOf(handle);
                if (index < 0)
                {
                    handles.Add(handle);
                    index = handles.Count - 1;
                }
                return $"[{index + 1}]";
            });
        }

        internal static string Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    // An asset the answer cites, with the number its marker has in the text, and where in it the
    // answer points: pages of a PDF, moments of a recording.
    internal class CitedAssetViewModel
    {
        private readonly GoBaseApiClient _api;
        private bool _loading;

        public int Number { get; }
        public AssetRowViewModel Row { get; }

        // "p. 2, 3" for a PDF. Null for a recording (it has Moments), a picture, or no cited page.
        public string Where { get; }

        // The cited seconds of a recording, each a button that plays it from there.
        public IReadOnlyList<MomentViewModel> Moments { get; } = Array.Empty<MomentViewModel>();
        public bool HasMoments => Moments.Count > 0;

        public CitedAssetViewModel(int number, AssetRowViewModel row, GoBaseApiClient api, IEnumerable<int> pages)
        {
            Number = number;
            Row = row;
            _api = api;
            if (pages == null)
                return;

            switch (row.Asset.SourceKind)
            {
                case FileKind.Video or FileKind.Audio:
                    // Page 1 is second 0.
                    Moments = pages.Select(page => Math.Max(0, page - 1)).Distinct().Select(second =>
                        new MomentViewModel(
                            MediaPlayerWindow.Stamp(TimeSpan.FromSeconds(second)),
                            new RelayCommand(async () => await PlayFromAsync(second)))).ToList();
                    break;
                case FileKind.Pdf:
                    Where = "p. " + string.Join(", ", pages);
                    break;
            }
        }

        // Plays the recording from that second in the add-in's own player, which can start anywhere;
        // the default Windows player cannot be told where to start.
        private async Task PlayFromAsync(int second)
        {
            var asset = Row.Asset;
            if (MediaPlayerWindow.TrySeek(asset.AssetId, second) || _loading)
                return;

            _loading = true;
            Row.RowStatus = $"Downloading the {asset.SourceKind}...";
            try
            {
                var path = await DocumentOpener.DownloadPdfAsync(_api, asset);
                Row.RowStatus = null;
                MediaPlayerWindow.ShowAt(asset.AssetId, path, asset.Name, second, reason =>
                {
                    // Not a format this player has a codec for. The default app may.
                    var stamp = MediaPlayerWindow.Stamp(TimeSpan.FromSeconds(second));
                    try
                    {
                        DocumentOpener.Open(path);
                        Row.RowStatus = $"The add-in's player cannot play this file, so it opened in the default app. Go to {stamp} there.";
                    }
                    catch (Exception ex)
                    {
                        Row.RowStatus = $"Saved to {path}, but it could not be played: {ex.Message}";
                    }
                });
            }
            catch (ApiException ex) when (ex.IsAuthFailure)
            {
                Row.RowStatus = "The server refused the API key.";
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"GoBase: playing {asset.AssetId} from {second} s failed: {ex}");
                Row.RowStatus = $"Could not play it: {ex.Message}";
            }
            finally
            {
                _loading = false;
            }
        }
    }

    internal record MomentViewModel(string Label, ICommand PlayCommand);

    // A count the answer gives: an asset's features in one place, with one filter. "Show on map"
    // draws exactly those features, read from /data with the same place and filter that made the
    // count, so the map shows what the number counted (GoBase-Web ADR-028).
    internal class AnswerLayerViewModel : PropertyChangedBase
    {
        private readonly GoBaseApiClient _api;
        private readonly string _assetId;
        private readonly FeatureQuery _only;
        private readonly GeoBox _box;
        private readonly long? _total;

        public string CountText { get; }
        public string Name { get; }

        // "amenity = school  ·  answer's area"
        public string Detail { get; }

        public bool CanZoom => _box != null;
        public ICommand ShowCommand { get; }
        public ICommand ZoomCommand { get; }

        private string _status;
        public string Status
        {
            get => _status;
            private set => SetProperty(ref _status, value);
        }

        private bool _isWorking;
        public bool IsWorking
        {
            get => _isWorking;
            private set
            {
                SetProperty(ref _isWorking, value);
                NotifyPropertyChanged(nameof(CanShow));
            }
        }

        public bool CanShow => !IsWorking;

        public AnswerLayerViewModel(JsonElement reference, GoBaseApiClient api)
        {
            _api = api;
            _assetId = ChatTurnViewModel.Text(reference, "asset_id");
            Name = ChatTurnViewModel.Text(reference, "name") ?? "layer";

            if (reference.TryGetProperty("total", out var total) && total.TryGetInt64(out var count))
                _total = count;
            CountText = _total?.ToString("N0", CultureInfo.CurrentCulture) ?? "–";

            string column = null, op = null;
            var values = new List<string>();
            if (reference.TryGetProperty("filter", out var filter) && filter.ValueKind == JsonValueKind.Object)
            {
                column = ChatTurnViewModel.Text(filter, "column");
                op = ChatTurnViewModel.Text(filter, "op");
                if (filter.TryGetProperty("value", out var value))
                    values.AddRange(value.ValueKind == JsonValueKind.Array
                        ? value.EnumerateArray().Select(AsText)
                        : new[] { AsText(value) });
            }

            var area = ChatTurnViewModel.Text(reference, "area");
            _box = BoxOf(reference, area);
            _only = new FeatureQuery(area, column, op, values);

            var filterText = column == null
                ? null
                : $"{column} {(op == "equals" ? "=" : op)} {string.Join(", ", values)}";
            Detail = string.Join("  ·  ", new[] { filterText, _box == null ? "whole asset" : "answer's area" }
                .Where(part => part != null));

            ShowCommand = new RelayCommand(async () => await ShowAsync());
            ZoomCommand = new RelayCommand(async () => await ZoomAsync());
        }

        private async Task ShowAsync()
        {
            if (IsWorking)
                return;
            if (!MapExtent.HasActiveMap)
            {
                Status = "Open a map in ArcGIS Pro first.";
                return;
            }

            IsWorking = true;
            try
            {
                var layerName = _only.Column == null ? Name : $"{Name} · {string.Join(", ", _only.Values)}";
                var progress = new Progress<string>(message => Status = message);
                // An area travels in the query; a reference with only a bbox uses that.
                var result = await VectorViewRefresher.AddAnswerLayerAsync(
                    _api, _assetId, layerName, _only.Area == null ? _box : null, _only, progress);

                Status = result.FeatureCount == 0
                    ? "The server returned no features for this count."
                    : $"On the map: {result.FeatureCount:N0} features"
                        + (result.Truncated ? ", the first of more. " : ". ")
                        + (_total != null && !result.Truncated && result.FeatureCount + result.Skipped != _total
                            ? $"The answer counted {_total:N0}; the data may have changed since."
                            : "")
                        + (result.Skipped > 0 ? $" {result.Skipped:N0} without a usable geometry were skipped." : "");
                if (result.FeatureCount > 0)
                    await ZoomAsync();
            }
            catch (ApiException ex) when (ex.IsAuthFailure)
            {
                Status = "The server refused the API key.";
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"GoBase: showing an answer's layer of {_assetId} failed: {ex}");
                Status = $"Could not add the layer: {ex.Message}";
            }
            finally
            {
                IsWorking = false;
            }
        }

        private async Task ZoomAsync()
        {
            if (_box == null || !MapExtent.HasActiveMap)
                return;
            try
            {
                await MapExtent.ZoomToAsync(_box);
            }
            catch (Exception ex)
            {
                ErrorLog.Write($"GoBase: zooming to an answer's area failed: {ex.Message}");
            }
        }

        // A filter value as the query string carries it: text as it is, numbers as written.
        private static string AsText(JsonElement value) =>
            value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();

        // The place as a box: the reference's bbox, or the bounds of its area polygon (WKT).
        private static GeoBox BoxOf(JsonElement reference, string area)
        {
            if (reference.TryGetProperty("bbox", out var bbox) && bbox.ValueKind == JsonValueKind.Array
                && bbox.GetArrayLength() == 4)
                return GeoBox.FromArray(bbox.EnumerateArray().Select(n => n.GetDouble()).ToArray());
            if (area == null)
                return null;

            // Every number in "POLYGON((lon lat, lon lat, ...))", in pairs.
            var numbers = Regex.Matches(area, @"-?\d+(\.\d+)?([eE][-+]?\d+)?")
                .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))
                .ToArray();
            if (numbers.Length < 6 || numbers.Length % 2 != 0)
                return null;

            var lons = numbers.Where((_, i) => i % 2 == 0).ToArray();
            var lats = numbers.Where((_, i) => i % 2 == 1).ToArray();
            return new GeoBox(lons.Min(), lats.Min(), lons.Max(), lats.Max());
        }
    }
}

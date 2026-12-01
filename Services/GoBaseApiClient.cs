using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GoBase.Models;

namespace GoBase.Services
{
	// One method per GoBase-Web endpoint the add-in uses. Paths and parameters follow backend/openapi.yaml.
	// What an answer counted, beyond the asset itself: a place as WKT (or null) and one attribute
	// filter (Column null for none). Op is the server's word: equals, contains, in, < or >.
	internal record FeatureQuery(string Area, string Column, string Op, IReadOnlyList<string> Values);

	internal class GoBaseApiClient
	{
		// A feature page can take a while when the server scans a large GeoParquet file.
		private static readonly TimeSpan FeaturePageTimeout = TimeSpan.FromMinutes(2);

		// A document's file is read whole from the lake before the first byte is sent, and a video is
		// far larger than a PDF.
		private static readonly TimeSpan PdfTimeout = TimeSpan.FromMinutes(10);

		// The server allows the agent 120 s of silence between two pieces of an answer; a little more here.
		private static readonly TimeSpan AnswerStall = TimeSpan.FromSeconds(150);

		private readonly ApiClient _api;
		public GoBaseApiClient(ApiClient api) { _api = api; }

		public Task<UserIdentity> GetMeAsync() =>
			_api.GetAsync<UserIdentity>("/api/auth/me");

		// Trades a username and password for an API key named after this computer.
		// The server revokes the user's earlier key of the same name, so a computer keeps one.
		public Task<ApiKeyIssued> IssueApiKeyAsync(string username, string password, string name) =>
			_api.PostJsonAsync<ApiKeyIssued>("/api/auth/api-keys", new { username, password, name });

		public Task<AssetPage> ListAssetsAsync(
			string search, IEnumerable<string> dataTypes, GeoBox bbox, int limit, int offset)
		{
			var query = new List<string> { $"limit={limit}", $"offset={offset}" };
			if (!string.IsNullOrWhiteSpace(search))
				query.Add("q=" + Uri.EscapeDataString(search.Trim()));
			foreach (var dataType in dataTypes ?? Array.Empty<string>())
				query.Add("data_type=" + Uri.EscapeDataString(dataType));
			if (bbox != null)
				query.Add("bbox=" + bbox.ToQueryValue());

			return _api.GetAsync<AssetPage>("/api/catalog/assets?" + string.Join("&", query));
		}

		// only narrows the page to a drawn area and one attribute filter, as an answer's layer needs
		// (GoBase-Web ADR-028). An area replaces bbox.
		public Task<FeaturePage> GetFeaturePageAsync(
			string assetId, GeoBox bbox, long? cursor, CancellationToken cancellationToken = default,
			FeatureQuery only = null)
		{
			var query = new List<string>();
			if (only?.Area != null)
				query.Add("area=" + Uri.EscapeDataString(only.Area));
			else if (bbox != null)
				query.Add("bbox=" + bbox.ToQueryValue());
			if (only?.Column != null)
			{
				query.Add("filter_column=" + Uri.EscapeDataString(only.Column));
				query.Add("filter_op=" + Uri.EscapeDataString(only.Op));
				// Repeated for "in"; every other operator has one value.
				foreach (var value in only.Values)
					query.Add("filter_value=" + Uri.EscapeDataString(value));
			}
			if (cursor != null)
				query.Add($"cursor={cursor}");

			var path = $"/api/map/assets/{Uri.EscapeDataString(assetId)}/data";
			if (query.Count > 0)
				path += "?" + string.Join("&", query);
			return _api.GetAsync<FeaturePage>(path, FeaturePageTimeout, cancellationToken);
		}

		// Where a raster is in the lake, and credentials that read it for a while (an hour by default).
		// Each call issues a new set. 503 when the server does not serve rasters or cannot reach the lake.
		public Task<RasterAccess> GetRasterAccessAsync(string assetId) =>
			_api.GetAsync<RasterAccess>($"/api/map/assets/{Uri.EscapeDataString(assetId)}/raster-access");

		// Asks one question in a chat session and streams the answer's events: "step", "text",
		// "reference", then "done" or "error" (backend/openapi.yaml, ChatTurnEvent). A session id the
		// server has not seen starts a new session. viewport is what the map shows, or null.
		// Needs GoBase-Web ADR-033: before it, a key gets 403 here.
		public IAsyncEnumerable<JsonElement> AskAsync(
			string sessionId, string prompt, GeoBox viewport, CancellationToken cancellationToken)
		{
			var context = new Dictionary<string, object>();
			if (viewport != null)
				context["viewport"] = new[] { viewport.MinLon, viewport.MinLat, viewport.MaxLon, viewport.MaxLat };

			return _api.PostEventStreamAsync(
				$"/api/chat/sessions/{Uri.EscapeDataString(sessionId)}/turns",
				new { prompt, context },
				AnswerStall,
				cancellationToken);
		}

		// The whole file behind a document (a PDF, a recording or a picture), saved into destinationFolder. Returns the file's path.
		public Task<string> DownloadDocumentPdfAsync(string assetId, string destinationFolder, string fallbackFileName) =>
			_api.DownloadAsync(
				$"/api/catalog/assets/{Uri.EscapeDataString(assetId)}/pdf",
				destinationFolder,
				fallbackFileName,
				PdfTimeout);
	}
}

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GoBase.Models;

namespace GoBase.Services
{
	// A document's file (a PDF, a recording or a picture): downloaded whole, then opened in the
	// computer's default app for it.
	internal static class DocumentOpener
	{
		// Returns the saved file's path.
		public static Task<string> DownloadPdfAsync(GoBaseApiClient api, AssetItem asset)
		{
			// One folder per asset, so two documents whose files share a name never overwrite each other.
			var folder = Path.Combine(Path.GetTempPath(), "gobase_downloads", asset.AssetId);
			// Used only when the server sends no file name. A recording's name already ends in its type.
			var fallbackName = string.IsNullOrWhiteSpace(asset.Name) ? asset.AssetId : asset.Name;
			if (FileKind.Of(fallbackName) == null)
				fallbackName += ".pdf";
			fallbackName = Path.GetInvalidFileNameChars().Aggregate(fallbackName, (name, c) => name.Replace(c, '_'));

			return api.DownloadDocumentPdfAsync(asset.AssetId, folder, fallbackName);
		}

		// Throws when Windows has no app registered for the file type, and for any file that is not a
		// PDF, a recording or a picture: the server names the file, and opening a name is running
		// it when the name ends in .exe or .bat.
		public static void Open(string path)
		{
			if (FileKind.Of(path) == null)
				throw new InvalidOperationException("it is not a PDF, a recording or a picture");
			Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
		}
	}
}

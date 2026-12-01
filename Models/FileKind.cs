using System;
using System.Collections.Generic;
using System.IO;

namespace GoBase.Models
{
	// What kind of file a document was made from, read off its name. The catalog files a video, a
	// voice note and a picture as documents too, next to PDFs; the lists are the data platform's own
	// (gobase/modalities/document/formats.py).
	internal static class FileKind
	{
		public const string Pdf = "pdf";
		public const string Video = "video";
		public const string Audio = "audio";
		public const string Image = "image";

		private static readonly HashSet<string> AudioSuffixes = new(StringComparer.OrdinalIgnoreCase)
			{ ".mp3", ".wav", ".m4a", ".ogg", ".opus", ".oga", ".flac", ".aac", ".wma", ".amr" };
		private static readonly HashSet<string> VideoSuffixes = new(StringComparer.OrdinalIgnoreCase)
			{ ".mp4", ".mov", ".mkv", ".webm", ".avi", ".m4v", ".mpg", ".mpeg", ".wmv", ".3gp" };
		private static readonly HashSet<string> ImageSuffixes = new(StringComparer.OrdinalIgnoreCase)
			{ ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

		// Null for a name that is none of the four, such as one with no suffix.
		public static string Of(string fileName)
		{
			string suffix;
			try
			{
				suffix = Path.GetExtension(fileName ?? "");
			}
			catch (ArgumentException)
			{
				return null;
			}

			if (suffix.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return Pdf;
			if (VideoSuffixes.Contains(suffix)) return Video;
			if (AudioSuffixes.Contains(suffix)) return Audio;
			if (ImageSuffixes.Contains(suffix)) return Image;
			return null;
		}

		// "1 min 35 s". A recording's length, which the catalog keeps where a PDF's page count is.
		public static string Duration(int seconds) =>
			seconds < 60 ? $"{seconds} s"
			: seconds < 3600 ? $"{seconds / 60} min {seconds % 60} s"
			: $"{seconds / 3600} h {seconds % 3600 / 60} min";
	}
}

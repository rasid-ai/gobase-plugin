using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GoBase.Pages.Chat
{
    // Shows an answer in a TextBlock with the little formatting an answer carries: **bold**, list
    // lines, headings, *italics*, and citation marks ([1]) as small numbered badges. Set RichText.Source in place
    // of Text. Unfinished marks, as in a half-streamed answer, show as plain text.
    // ponytail: no tables, links or nested lists; add a Markdown library if answers start to use them.
    public static class RichText
    {
        private static readonly Brush CitationBrush = Frozen("#0F6B52");
        private static readonly Brush BadgeBrush = Frozen("#D9F0E7");
        private static readonly Regex Token = new(
            @"\*\*(.+?)\*\*|\*(\S(?:[^*\n]*?\S)?)\*|\[(\d{1,3})\]", RegexOptions.Compiled);
        private static readonly Regex Heading = new(@"^#{1,4} +(.+?)\s*$", RegexOptions.Compiled | RegexOptions.Multiline);
        private static readonly Regex Bullet = new(@"^([ \t]*)[-*] +", RegexOptions.Compiled | RegexOptions.Multiline);

        public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
            "Source", typeof(string), typeof(RichText), new PropertyMetadata(null, OnSourceChanged));

        public static string GetSource(DependencyObject element) => (string)element.GetValue(SourceProperty);
        public static void SetSource(DependencyObject element, string value) => element.SetValue(SourceProperty, value);

        // The same text with the formatting marks taken out, for the clipboard.
        public static string Plain(string source) =>
            Bullet.Replace(Heading.Replace(source ?? "", "$1"), "$1•  ").Replace("*", "");

        private static void OnSourceChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
        {
            if (element is not TextBlock block)
                return;

            block.Inlines.Clear();
            var text = Bullet.Replace(Heading.Replace(e.NewValue as string ?? "", "**$1**"), "$1•  ");

            var last = 0;
            foreach (Match match in Token.Matches(text))
            {
                // A citation sits against the word it follows, not a space away from it.
                var before = text[last..match.Index].Replace("**", "");
                if (match.Groups[3].Success)
                    before = before.TrimEnd(' ');
                if (before.Length > 0)
                    block.Inlines.Add(new Run(before));

                if (match.Groups[1].Success)
                {
                    block.Inlines.Add(new Run(match.Groups[1].Value) { FontWeight = FontWeights.SemiBold });
                }
                else if (match.Groups[2].Success)
                {
                    block.Inlines.Add(new Run(match.Groups[2].Value) { FontStyle = FontStyles.Italic });
                }
                else
                {
                    // The same small round badge the source list numbers its rows with.
                    var badge = new Border
                    {
                        Background = BadgeBrush,
                        CornerRadius = new CornerRadius(7),
                        MinWidth = 14,
                        Height = 14,
                        Padding = new Thickness(3.5, 0, 3.5, 0),
                        Margin = new Thickness(2, 0, 1, 0),
                        Child = new TextBlock
                        {
                            Text = match.Groups[3].Value,
                            FontSize = 9.5,
                            FontWeight = FontWeights.Bold,
                            Foreground = CitationBrush,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    };
                    block.Inlines.Add(new InlineUIContainer(badge) { BaselineAlignment = BaselineAlignment.Center });
                }
                last = match.Index + match.Length;
            }
            if (last < text.Length)
                block.Inlines.Add(new Run(text[last..].Replace("**", "")));
        }

        private static Brush Frozen(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
    }
}

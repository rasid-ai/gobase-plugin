using System.Windows.Controls;

namespace GoBase.Pages.Chat
{
    public partial class ChatView : UserControl
    {
        // True while the view is at the bottom, so the answer is followed only when the reader has
        // not scrolled up to read something earlier.
        private bool _atBottom = true;

        public ChatView()
        {
            InitializeComponent();
            Loaded += (_, _) => QuestionBox.Focus();
        }

        private void OnTurnsScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (e.ExtentHeightChange == 0)
                _atBottom = TurnsScroll.VerticalOffset >= TurnsScroll.ScrollableHeight - 2;
            else if (_atBottom)
                TurnsScroll.ScrollToEnd();
        }
    }
}

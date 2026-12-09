// The test-build terms dialog (layout in TermsWindow.xaml). Shown by the game page before a first install, and again
// read-only from the Build tab.
using System.Windows;

namespace ParasiteGames.Launcher
{
    /// <summary>The test-build terms, which the Blackthorn installer shows on its own when run by hand. The launcher installs
    /// quietly, so it asks here instead (once per version of the terms).</summary>
    public partial class TermsWindow : Window
    {
        /// <param name="game">The game's name, for the heading text.</param>
        /// <param name="terms">The full terms text, shown in a scrolling box.</param>
        public TermsWindow(string game, string terms)
        {
            InitializeComponent();
            Sub.Text = $"{game} is a confidential test build. Please read the terms: installing it means you agree to them.";
            Body.Text = terms;
        }

        /// <summary>Just to read them again (from a game's Build tab).</summary>
        public void ReadOnlyMode()
        {
            Heading.Text = "TEST-BUILD TERMS";
            Sub.Text = "What you agreed to when you installed the test build.";
            Agree.Visibility = Visibility.Collapsed;
            OkButton.Content = "CLOSE";
            OkButton.IsEnabled = true;
        }

        // The OK button stays disabled until the "I agree" box is ticked. ShowDialog() returns true only after that.
        void Agree_Changed(object sender, RoutedEventArgs e) => OkButton.IsEnabled = Agree.IsChecked == true;
        void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
        void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}

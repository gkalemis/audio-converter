using System.Diagnostics;
using System.Windows;
using System.Windows.Navigation;

namespace AudioConverter;

public partial class AboutWindow : Window
{
    private const string AuthorName = "George Kalemis";
    private const string GitHubProfile = "https://github.com/gkalemis";

    public AboutWindow()
    {
        InitializeComponent();
        VersionLabel.Text = MainWindow.ReleaseVersion;
        AuthorLabel.Text = AuthorName;
        AuthorLabel.Visibility = AuthorName.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        if (Uri.TryCreate(GitHubProfile, UriKind.Absolute, out var profile))
        {
            GitHubLink.NavigateUri = profile;
            GitHubLink.Inlines.Add(profile.AbsolutePath.Trim('/'));
        }
        else GitHubRow.Visibility = Visibility.Collapsed;
    }

    private void OpenGitHub(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show(this, e.Uri.AbsoluteUri, "GitHub profile");
        }
        e.Handled = true;
    }
}


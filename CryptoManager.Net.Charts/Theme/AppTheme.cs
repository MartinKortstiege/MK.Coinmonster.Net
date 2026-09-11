using MudBlazor;

namespace CryptoManager.Net.Charts.Theme;

/// <summary>
/// The dark palette CryptoManager.Net.UI's MainLayout.razor already defines inline - lifted out here so
/// both CryptoManager.Net.UI and CryptoSeeker.Net's MudThemeProvider render identically. If
/// MainLayout.razor's own palette changes, update it here too (or better, point MainLayout at this class).
/// </summary>
public static class AppTheme
{
    public static readonly MudTheme Dark = new()
    {
        PaletteDark = new PaletteDark
        {
            Primary = Colors.BlueGray.Darken2,
            Secondary = Colors.Orange.Darken4,
            Background = "#111",
            AppbarBackground = "#161a1c",
            DrawerBackground = "#161a1c",
            TextPrimary = Colors.Gray.Lighten2,
            Surface = "#161a1c"
        }
    };
}

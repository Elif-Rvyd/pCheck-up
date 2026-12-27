using Microsoft.UI.Xaml;

namespace Ekspertiz.Desktop.Converters;

public static class UiHelpers
{
    public static Visibility BoolToVisibility(bool value) =>
        value ? Visibility.Visible : Visibility.Collapsed;

    public static Visibility InverseBoolToVisibility(bool value) =>
        value ? Visibility.Collapsed : Visibility.Visible;

    public static double BoolToCardOpacity(bool isConnected) =>
        isConnected ? 1.0 : 0.55;
}

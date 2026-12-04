namespace WslcAgent.App;

public partial class MainPage : ContentPage
{
    public MainPage()
    {
        InitializeComponent();
#if IOS
        // The page stays out of the notch, the home bar and the keyboard.
        SafeAreaEdges = SafeAreaEdges.All;
#endif
    }
}

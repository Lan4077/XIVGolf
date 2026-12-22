namespace XIVGolf;

/// <summary>The plugin's chat messages (this client only), all with the "[Golf]" prefix.</summary>
internal static class GolfChat
{
    private const string Prefix = "[Golf] ";

    public static void Print(string message) => Plugin.ChatGui.Print(Prefix + message);

    public static void Error(string message) => Plugin.ChatGui.PrintError(Prefix + message);
}

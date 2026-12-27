namespace PrismForge.Core.Data;

public static class AppPaths
{
    public static string BaseDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismForge");

    public static string ModelsDir => Path.Combine(BaseDir, "models");
    public static string HistoryDir => Path.Combine(BaseDir, "history");
    public static string RecipesDir => Path.Combine(BaseDir, "recipes");
    public static string LogsDir => Path.Combine(BaseDir, "logs");
    public static string PreferencesPath => Path.Combine(BaseDir, "preferences.json");
}

namespace LyricSky;

static class AppInfo
{
    public const string Name = "LyricSky";
    // Compte GitHub qui publie le projet (voir le README, « For maintainers »).
    // Si c'est le jeton OWNER, la recherche de nouvelle version est désactivée, et le workflow refuse de publier une version.
    public const string Repo = "svalbard211-source/lyricsky";
    public static string RepoUrl => "https://github.com/" + Repo;
    public static bool RepoConfigured => !Repo.StartsWith(Placeholder);
    const string Placeholder = "OWN" + "ER/";   // coupé en deux : un rechercher-remplacer de OWNER ne le touche pas

    public static readonly Version Version = typeof(AppInfo).Assembly.GetName().Version ?? new Version(1, 0, 0);
    public static string VersionText => $"{Version.Major}.{Version.Minor}.{Math.Max(0, Version.Build)}";
    // LRCLIB demande que chaque client s'identifie : nom, version et lien du projet
    public static string UserAgent => $"LyricSky/{VersionText} (+https://github.com/{Repo})";

    // Tout ce que l'appli écrit va dans %LOCALAPPDATA%\LyricSky (jamais à côté de l'exe, qui peut être en lecture seule)
    public static readonly string DataDir = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LyricSky");
    public static string Sub(string name) => System.IO.Path.Combine(DataDir, name);

    // Lancé avec Windows (clé Run posée par l'installeur, si l'utilisateur l'a demandé) : la fenêtre démarre rangée
    // dans la barre des tâches et n'apparaît qu'avec les premières paroles.
    public static readonly bool Background = Environment.GetCommandLineArgs().Skip(1)
        .Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase));

    // Journal de diagnostic : seulement si l'appli est lancée avec --log (il contient les titres écoutés)
    public static readonly bool LogEnabled = Environment.GetCommandLineArgs().Skip(1)
        .Any(a => a.Equals("--log", StringComparison.OrdinalIgnoreCase));
}

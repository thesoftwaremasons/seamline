namespace Seamline.Cli;

internal static class InputResolver
{
    private static readonly string[] Extensions = [".slnx", ".sln", ".csproj"];

    public static string? Resolve(string path, out string? error)
    {
        error = null;
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            if (Extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
            {
                return full;
            }

            error = $"'{path}' is not a .sln, .slnx or .csproj file.";
            return null;
        }

        if (!Directory.Exists(full))
        {
            error = $"'{path}' does not exist.";
            return null;
        }

        foreach (var extension in Extensions)
        {
            var candidates = Directory.GetFiles(full, "*" + extension);
            if (candidates.Length == 1)
            {
                return candidates[0];
            }

            if (candidates.Length > 1)
            {
                error = $"'{path}' contains several {extension} files. Pass one explicitly.";
                return null;
            }
        }

        error = $"No .sln, .slnx or .csproj file found in '{path}'.";
        return null;
    }
}

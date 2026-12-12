using System;
using System.IO;

namespace GoldenAxe;

internal static class HeroPreference
{
    private static readonly string s_file = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeanTheCoder", "GoldenAxe", "hero.txt");
    private static int s_selected = Load();

    internal static int Selected
    {
        get => s_selected;
        set
        {
            if (value == s_selected)
                return;
            s_selected = value;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(s_file)!);
                File.WriteAllText(s_file, value.ToString());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(e.Message);
            }
        }
    }

    private static int Load()
    {
        try
        {
            if (File.Exists(s_file) && int.TryParse(File.ReadAllText(s_file), out var hero) && hero >= 0)
                return hero;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning(e.Message);
        }
        return 2;
    }
}

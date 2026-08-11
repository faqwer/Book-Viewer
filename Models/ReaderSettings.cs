namespace Book_Viewer.Models;

public class ReaderSettings
{
    public double FontSize { get; set; } = 20;

    public double Opacity { get; set; } = 1.0;

    public bool DarkMode { get; set; } = true;

    public bool AlwaysOnTop { get; set; } = false;

    public double WindowWidth { get; set; } = 1400;

    public double WindowHeight { get; set; } = 850;
}
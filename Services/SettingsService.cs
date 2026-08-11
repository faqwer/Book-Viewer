using System.IO;
using System.Text.Json;
using Book_Viewer.Models;

namespace Book_Viewer.Services;

public static class SettingsService
{
    private static readonly string SettingsDirectory =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            "Book-Viewer");

    private static readonly string SettingsFile =
        Path.Combine(
            SettingsDirectory,
            "settings.json");


    public static ReaderSettings Load()
    {
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return new ReaderSettings();
            }

            string json =
                File.ReadAllText(SettingsFile);

            ReaderSettings? settings =
                JsonSerializer.Deserialize<ReaderSettings>(json);

            return settings ?? new ReaderSettings();
        }
        catch
        {
            return new ReaderSettings();
        }
    }


    public static void Save(
        ReaderSettings settings)
    {
        try
        {
            if (!Directory.Exists(SettingsDirectory))
            {
                Directory.CreateDirectory(
                    SettingsDirectory);
            }

            string json =
                JsonSerializer.Serialize(
                    settings,
                    new JsonSerializerOptions
                    {
                        WriteIndented = true
                    });

            File.WriteAllText(
                SettingsFile,
                json);
        }
        catch
        {
            // 설정 저장 실패가 프로그램 종료로
            // 이어지지 않도록 무시
        }
    }
}
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using Book_Viewer.Models;

namespace Book_Viewer.Services;

public static class LibraryService
{
    private static readonly string LibraryDirectory =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            "Book-Viewer");

    private static readonly string LibraryFile =
        Path.Combine(
            LibraryDirectory,
            "library.json");

    private static readonly string BackupFile =
        Path.Combine(
            LibraryDirectory,
            "library.bak.json");

    private static readonly string TempFile =
        Path.Combine(
            LibraryDirectory,
            "library.tmp.json");


    // SettingsService와 달리 서재에는 한글 제목·북마크 문장이 들어간다.
    // UnsafeRelaxedJsonEscaping이 없으면 전부 \uXXXX로 저장돼
    // 사람이 파일을 열어봐도 읽을 수 없다.
    private static readonly JsonSerializerOptions WriteOptions =
        new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };


    // =========================================================
    // LOAD
    // =========================================================

    // SettingsService처럼 "예외 → 기본값 반환"으로 하면
    // JSON이 한 번 깨졌을 때 서재가 소리 없이 전멸한다.
    // 그래서 단계적으로 후퇴한다.

    public static LibraryData Load()
    {
        LibraryData? data =
            TryRead(LibraryFile);

        if (data != null)
        {
            return Normalize(data);
        }

        LibraryData? backup =
            TryRead(BackupFile);

        if (backup != null)
        {
            // 다음 저장 때 본 파일이 자동으로 복구된다
            return Normalize(backup);
        }

        // 둘 다 실패. 본 파일이 남아 있다면 깨진 것이므로
        // 이름만 바꿔 보존한다 (사용자 데이터는 디스크에 남고,
        // 깨진 파일이 비켜나서 이후 저장이 막히지 않는다).
        PreserveCorruptFile();

        return new LibraryData();
    }


    private static LibraryData? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            string json =
                File.ReadAllText(path);

            return JsonSerializer.Deserialize<LibraryData>(json);
        }
        catch
        {
            return null;
        }
    }


    private static LibraryData Normalize(LibraryData data)
    {
        data.Books ??= new List<Book>();

        data.LastOpenedFilePath ??= "";

        data.PendingBookDeletions ??= new List<string>();

        data.SyncUserId ??= "";

        data.Books.RemoveAll(
            x => x == null ||
                 string.IsNullOrWhiteSpace(x.FilePath));

        foreach (Book book in data.Books)
        {
            book.Bookmarks ??= new List<Bookmark>();
        }

        return data;
    }


    private static void PreserveCorruptFile()
    {
        try
        {
            if (!File.Exists(LibraryFile))
            {
                return;
            }

            string stamp =
                DateTime.Now.ToString("yyyyMMdd-HHmmss");

            string target =
                Path.Combine(
                    LibraryDirectory,
                    $"library.corrupt-{stamp}.json");

            File.Move(
                LibraryFile,
                target,
                true);
        }
        catch
        {
            // 시작이 조용해야 하므로 MessageBox는 띄우지 않는다
        }
    }


    // =========================================================
    // SAVE
    // =========================================================

    public static void Save(
        LibraryData data)
    {
        try
        {
            if (!Directory.Exists(LibraryDirectory))
            {
                Directory.CreateDirectory(
                    LibraryDirectory);
            }

            string json =
                JsonSerializer.Serialize(
                    data,
                    WriteOptions);

            // WriteAllText 도중 크래시하면 서재가 통째로 깨진다.
            // 임시 파일에 먼저 쓰고 원자적으로 교체한다.
            File.WriteAllText(
                TempFile,
                json);

            if (File.Exists(LibraryFile))
            {
                // 교체가 원자적이고 직전 버전이 .bak으로 자동 보존된다
                // (같은 볼륨 필수 → 셋 다 같은 폴더)
                File.Replace(
                    TempFile,
                    LibraryFile,
                    BackupFile);
            }
            else
            {
                File.Move(
                    TempFile,
                    LibraryFile);
            }
        }
        catch
        {
            // 저장 실패가 프로그램 종료로 이어지지 않도록 무시.
            // 단, 찌꺼기 temp는 지운다 — 다음 File.Replace가
            // 이걸 본 파일로 승격시키면 안 되기 때문.
            TryDeleteTemp();
        }
    }


    private static void TryDeleteTemp()
    {
        try
        {
            if (File.Exists(TempFile))
            {
                File.Delete(TempFile);
            }
        }
        catch
        {
        }
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Book_Viewer.Services;

public sealed class SupabaseSession
{
    public string AccessToken { get; set; } = "";

    public string RefreshToken { get; set; } = "";

    // UTC
    public DateTime ExpiresAt { get; set; }

    public string UserId { get; set; } = "";

    public string Email { get; set; } = "";
}


// refresh token은 비밀번호나 다름없다. 평문 JSON으로 두지 않고
// DPAPI(CurrentUser)로 암호화해 같은 Windows 계정만 풀 수 있게 한다.
public static class SessionStore
{
    private static readonly string SessionDirectory =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            "Book-Viewer");

    private static readonly string SessionFile =
        Path.Combine(
            SessionDirectory,
            "session.dat");

    private static readonly string TempFile =
        Path.Combine(
            SessionDirectory,
            "session.tmp");

    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("Book-Viewer.session");


    public static SupabaseSession? Load()
    {
        try
        {
            if (!File.Exists(SessionFile))
            {
                return null;
            }

            byte[] plain =
                ProtectedData.Unprotect(
                    File.ReadAllBytes(SessionFile),
                    Entropy,
                    DataProtectionScope.CurrentUser);

            SupabaseSession? session =
                JsonSerializer.Deserialize<SupabaseSession>(plain);

            return string.IsNullOrEmpty(session?.RefreshToken)
                ? null
                : session;
        }
        catch
        {
            return null;
        }
    }


    public static void Save(SupabaseSession session)
    {
        try
        {
            Directory.CreateDirectory(SessionDirectory);

            byte[] cipher =
                ProtectedData.Protect(
                    JsonSerializer.SerializeToUtf8Bytes(session),
                    Entropy,
                    DataProtectionScope.CurrentUser);

            // LibraryService와 같은 이유로 임시 파일 → 원자적 교체
            File.WriteAllBytes(TempFile, cipher);

            File.Move(TempFile, SessionFile, true);
        }
        catch
        {
            // 세션을 못 남기면 다음 실행 때 다시 로그인하면 될 뿐이다
        }
    }


    public static void Clear()
    {
        try
        {
            if (File.Exists(SessionFile))
            {
                File.Delete(SessionFile);
            }
        }
        catch
        {
        }
    }
}

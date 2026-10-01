using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Book_Viewer.Services;

// 위치·북마크는 전부 "디코딩된 문자열의 인덱스"다.
// PC가 화면에 띄우는 문자열과 클라우드에 올리는 문자열이 글자 하나까지
// 같아야 폰에서도 같은 위치가 나온다. 그래서 읽기·인코딩을 여기 한 곳에 둔다.
public static class BookContentService
{
    // BOM 금지 — BOM이 붙으면 웹에서 모든 인덱스가 1씩 밀린다
    private static readonly UTF8Encoding Utf8NoBom =
        new(encoderShouldEmitUTF8Identifier: false);

    public static readonly string CloudDirectory =
        Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.ApplicationData),
            "Book-Viewer",
            "cloud");


    public static string ReadText(string path)
    {
        try
        {
            return File.ReadAllText(
                path,
                Encoding.UTF8);
        }
        catch
        {
            return File.ReadAllText(
                path,
                Encoding.Default);
        }
    }


    // \r\n은 절대 정규화하지 않는다. 바꾸는 순간 이후 모든 인덱스가 줄 수만큼 밀린다.
    public static byte[] Encode(string text)
    {
        return Utf8NoBom.GetBytes(text);
    }


    public static string Decode(byte[] bytes)
    {
        string text = Utf8NoBom.GetString(bytes);

        // 혹시 다른 경로로 BOM이 섞여 올라갔더라도 인덱스를 지킨다
        return text.Length > 0 && text[0] == '﻿'
            ? text.Substring(1)
            : text;
    }


    public static string Hash(string text)
    {
        return Convert.ToHexString(
                SHA256.HashData(Encode(text)))
            .ToLowerInvariant();
    }


    // 다른 기기에서 올라온 책을 이 PC에 받아 두는 위치
    public static string CloudPath(string remoteId)
    {
        return Path.Combine(
            CloudDirectory,
            remoteId + ".txt");
    }


    public static bool IsCloudCopy(string path)
    {
        try
        {
            return string.Equals(
                Path.GetDirectoryName(Path.GetFullPath(path)),
                Path.GetFullPath(CloudDirectory),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}

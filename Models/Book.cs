namespace Book_Viewer.Models;

public class Book
{
    public string Title { get; set; } = "";

    public string FilePath { get; set; } = "";

    public int LastPosition { get; set; }

    public DateTime LastReadTime { get; set; }

    public List<Bookmark> Bookmarks { get; set; } = new();


    // 위치 검증용 스탬프 (파일이 바뀌었는지 판단)
    // 전부 기본값 0이라 스탬프가 없는 구버전 데이터는
    // "검증 생략 = 그대로 신뢰"로 처리된다.

    public long FileLength { get; set; }

    public DateTime FileWriteTimeUtc { get; set; }

    public int TextLength { get; set; }
}

namespace Book_Viewer.Models;

public class Bookmark
{
    public string Title { get; set; } = "";

    public int Position { get; set; }

    public DateTime CreatedAt { get; set; }


    // 동기화 (docs/SYNC-PLAN.md)

    // 클라우드 bookmarks.id. 만들 때 기기에서 바로 발급한다
    public string RemoteId { get; set; } = "";

    // 한 번이라도 동기화된 북마크는 지우지 않고 표시만 남긴다.
    // 행이 그냥 없으면 "저쪽에서 지운 것"과 "이쪽에서 새로 만든 것"을
    // 구별할 수 없어 지운 북마크가 되살아난다.
    public bool Deleted { get; set; }

    // UTC
    public DateTime UpdatedAt { get; set; }

    public bool PendingPush { get; set; }
}
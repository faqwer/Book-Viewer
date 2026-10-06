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


    // 동기화 (docs/SYNC-PLAN.md)
    // 전부 비어 있으면 "아직 동기화 안 된 책"으로 처리된다.

    // 클라우드 books.id. 기기마다 FilePath가 다르므로
    // 기기 간 책 동일성은 이 값 하나로만 판단한다.
    public string RemoteId { get; set; } = "";

    // SHA-256(ReadTextFile 결과의 UTF-8 바이트). RemoteId가 없을 때 최초 매칭용
    public string ContentHash { get; set; } = "";

    // Storage에 실제로 올라가 있는 본문의 해시
    public string UploadedHash { get; set; } = "";

    // LastPosition을 마지막으로 바꾼 시각 (UTC). 기기 간 LWW 비교 기준
    public DateTime PositionUpdatedAt { get; set; }

    // 클라우드에 올린 PositionUpdatedAt. 다르면 push 대상
    public DateTime PositionPushedAt { get; set; }


    // 도서관 (supabase/schema.sql)

    // 이 책을 올린 계정 (books.user_id). 본문을 다시 올리고 공개 여부를 바꾸는 것은 올린 사람만
    public string OwnerId { get; set; } = "";

    // 도서관에 공개됨
    public bool IsPublic { get; set; }
}

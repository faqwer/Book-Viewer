namespace Book_Viewer.Models;

// Supabase 테이블 행. JSON은 snake_case (SupabaseService의 직렬화 옵션).
// 시각은 DateTimeOffset으로 받는다 — DateTime으로 받으면 System.Text.Json이
// "+00:00"을 로컬 시각으로 바꿔 버려서 UTC끼리의 LWW 비교가 틀어진다.

public sealed class BookRow
{
    public string Id { get; set; } = "";

    public string Title { get; set; } = "";

    public string ContentHash { get; set; } = "";

    public int TextLength { get; set; }

    public string? StoragePath { get; set; }

    public string? UploadedHash { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}


public sealed class ProgressRow
{
    public string BookId { get; set; } = "";

    public int Position { get; set; }

    public int TextLength { get; set; }

    public string Device { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; }
}


public sealed class BookmarkRow
{
    public string Id { get; set; } = "";

    public string BookId { get; set; } = "";

    public string Title { get; set; } = "";

    public int Position { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

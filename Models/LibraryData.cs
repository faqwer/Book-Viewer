namespace Book_Viewer.Models;

public class LibraryData
{
    public int Version { get; set; } = 1;

    // "마지막에 보던 책" 포인터를 ReaderSettings가 아니라 여기에 두면
    // 목록과 포인터가 한 번의 쓰기로 함께 저장돼 서로 어긋나지 않는다.
    public string LastOpenedFilePath { get; set; } = "";

    public List<Book> Books { get; set; } = new();


    // 서재에서 제거했지만 아직 클라우드에 tombstone을 못 올린 책의 RemoteId
    public List<string> PendingBookDeletions { get; set; } = new();

    // RemoteId들이 어느 계정의 것인지. 다른 계정으로 로그인하면 연결을 끊는다
    public string SyncUserId { get; set; } = "";
}

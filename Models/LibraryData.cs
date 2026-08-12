namespace Book_Viewer.Models;

public class LibraryData
{
    public int Version { get; set; } = 1;

    // "마지막에 보던 책" 포인터를 ReaderSettings가 아니라 여기에 두면
    // 목록과 포인터가 한 번의 쓰기로 함께 저장돼 서로 어긋나지 않는다.
    public string LastOpenedFilePath { get; set; } = "";

    public List<Book> Books { get; set; } = new();
}

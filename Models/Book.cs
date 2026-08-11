namespace Book_Viewer.Models;

public class Book
{
    public string Title { get; set; } = "";

    public string FilePath { get; set; } = "";

    public int LastPosition { get; set; }

    public DateTime LastReadTime { get; set; }

    public List<Bookmark> Bookmarks { get; set; } = new();
}
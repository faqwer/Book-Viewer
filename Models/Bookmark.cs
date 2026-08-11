namespace Book_Viewer.Models;

public class Bookmark
{
    public string Title { get; set; } = "";

    public int Position { get; set; }

    public DateTime CreatedAt { get; set; }
}
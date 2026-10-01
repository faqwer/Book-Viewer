namespace Book_Viewer.Services;

// Supabase 대시보드 → Project Settings → API (또는 Connect 버튼)에서 복사한다.
// anon(publishable) 키는 클라이언트에 노출되어도 되는 키다 — 실제 방어선은 RLS.
// service_role(secret) 키는 절대 여기에 넣지 않는다.
//
// web/config.js에도 같은 값을 넣어야 모바일이 같은 서재를 본다.
public static class SupabaseConfig
{
    public const string Url = "https://nougnlneehpkaibthlnq.supabase.co";

    public const string AnonKey = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6Im5vdWdubG5lZWhwa2FpYnRobG5xIiwicm9sZSI6ImFub24iLCJpYXQiOjE3ODY2NDk1MjksImV4cCI6MjEwMjIyNTUyOX0.9qYVR-JiRpJN5fn5So_4DzPYoc2Ejwcn4uZkaWdI4Ug";

    public const string ContentBucket = "book-content";


    public static bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Url) &&
        !string.IsNullOrWhiteSpace(AnonKey);
}

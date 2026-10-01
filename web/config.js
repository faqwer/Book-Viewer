// Supabase 대시보드 → Project Settings → API에서 복사한다.
// PC의 Services/SupabaseConfig.cs와 반드시 같은 값이어야 같은 서재를 본다.
// anon(publishable) 키는 공개되어도 되는 키다 — 실제 방어선은 RLS.
// service_role(secret) 키는 절대 넣지 않는다.
export const SUPABASE_URL = "https://nougnlneehpkaibthlnq.supabase.co";

export const SUPABASE_ANON_KEY = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJzdXBhYmFzZSIsInJlZiI6Im5vdWdubG5lZWhwa2FpYnRobG5xIiwicm9sZSI6ImFub24iLCJpYXQiOjE3ODY2NDk1MjksImV4cCI6MjEwMjIyNTUyOX0.9qYVR-JiRpJN5fn5So_4DzPYoc2Ejwcn4uZkaWdI4Ug";

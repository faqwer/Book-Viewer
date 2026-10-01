// Supabase 대시보드 → Project Settings → API에서 복사한다.
// PC의 Services/SupabaseConfig.cs와 반드시 같은 값이어야 같은 서재를 본다.
// anon(publishable) 키는 공개되어도 되는 키다 — 실제 방어선은 RLS.
// service_role(secret) 키는 절대 넣지 않는다.
export const SUPABASE_URL = "";

export const SUPABASE_ANON_KEY = "";

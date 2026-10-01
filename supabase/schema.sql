-- =========================================================
-- Book-Viewer 동기화 스키마
-- Supabase 대시보드 → SQL Editor에 통째로 붙여 넣고 Run.
-- 여러 번 실행해도 안전하다 (if not exists / or replace).
-- =========================================================


-- ---------------------------------------------------------
-- 테이블
-- ---------------------------------------------------------

create table if not exists public.books (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null default auth.uid() references auth.users(id) on delete cascade,
  title         text not null default '',
  content_hash  text not null,              -- SHA-256(디코딩 문자열의 UTF-8 바이트), 소문자 hex
  text_length   integer not null default 0, -- UTF-16 코드 유닛 수 (C# string.Length = JS String.length)
  storage_path  text,                       -- '{user_id}/{book_id}.txt'. null이면 아직 본문 미업로드
  uploaded_hash text,                       -- Storage에 실제로 올라가 있는 버전의 해시
  deleted_at    timestamptz,                -- tombstone. 물리 삭제 금지
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);

-- 읽던 위치. 스크롤마다 갱신되는 가장 시끄러운 데이터라 books와 분리한다.
-- updated_at은 서버가 아니라 클라이언트가 정한다 (LWW 비교 기준).
create table if not exists public.progress (
  book_id     uuid primary key references public.books(id) on delete cascade,
  user_id     uuid not null default auth.uid() references auth.users(id) on delete cascade,
  position    integer not null default 0,
  text_length integer not null default 0,
  device      text not null default '',     -- '이어서 보기' 배너 문구용
  updated_at  timestamptz not null default now()
);

-- id는 클라이언트가 만든다 (오프라인에서 만든 북마크도 같은 id로 올라가도록).
create table if not exists public.bookmarks (
  id         uuid primary key,
  book_id    uuid not null references public.books(id) on delete cascade,
  user_id    uuid not null default auth.uid() references auth.users(id) on delete cascade,
  title      text not null default '',
  position   integer not null,
  deleted_at timestamptz,                   -- tombstone. 지운 북마크가 되살아나지 않게
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create unique index if not exists books_user_hash_idx
  on public.books (user_id, content_hash) where deleted_at is null;

create index if not exists bookmarks_book_idx
  on public.bookmarks (book_id);


-- ---------------------------------------------------------
-- RLS — 자기 행만 읽고 쓴다
-- progress / bookmarks는 남의 book_id에 행을 붙이지 못하도록 책 소유도 확인한다.
-- ---------------------------------------------------------

alter table public.books     enable row level security;
alter table public.progress  enable row level security;
alter table public.bookmarks enable row level security;

drop policy if exists "own rows" on public.books;
create policy "own rows" on public.books
  for all to authenticated
  using (auth.uid() = user_id) with check (auth.uid() = user_id);

drop policy if exists "own rows" on public.progress;
create policy "own rows" on public.progress
  for all to authenticated
  using (auth.uid() = user_id)
  with check (auth.uid() = user_id
              and exists (select 1 from public.books b
                          where b.id = book_id and b.user_id = auth.uid()));

drop policy if exists "own rows" on public.bookmarks;
create policy "own rows" on public.bookmarks
  for all to authenticated
  using (auth.uid() = user_id)
  with check (auth.uid() = user_id
              and exists (select 1 from public.books b
                          where b.id = book_id and b.user_id = auth.uid()));


-- ---------------------------------------------------------
-- 위치 저장 — 더 새로운 값만 반영 (LWW)
-- 오프라인이던 기기가 나중에 옛 위치를 올려도 최신 위치를 덮지 못한다.
-- security invoker라 RLS가 그대로 적용된다.
-- ---------------------------------------------------------

create or replace function public.save_progress(
  p_book_id     uuid,
  p_position    integer,
  p_text_length integer,
  p_device      text,
  p_updated_at  timestamptz)
returns void
language sql
security invoker
as $$
  insert into public.progress (book_id, position, text_length, device, updated_at)
  values (p_book_id, p_position, p_text_length, p_device, p_updated_at)
  on conflict (book_id) do update
    set position    = excluded.position,
        text_length = excluded.text_length,
        device      = excluded.device,
        updated_at  = excluded.updated_at
    where public.progress.updated_at < excluded.updated_at;
$$;


-- ---------------------------------------------------------
-- Realtime (모바일 웹이 구독)
-- ---------------------------------------------------------

do $$
begin
  begin
    alter publication supabase_realtime add table public.books;
  exception when duplicate_object then null;
  end;
  begin
    alter publication supabase_realtime add table public.progress;
  exception when duplicate_object then null;
  end;
  begin
    alter publication supabase_realtime add table public.bookmarks;
  exception when duplicate_object then null;
  end;
end $$;


-- ---------------------------------------------------------
-- Storage — 본문 txt. 반드시 private.
-- 경로: '{user_id}/{book_id}.txt'
-- ---------------------------------------------------------

insert into storage.buckets (id, name, public)
values ('book-content', 'book-content', false)
on conflict (id) do update set public = false;

drop policy if exists "book-content own read" on storage.objects;
create policy "book-content own read" on storage.objects
  for select to authenticated
  using (bucket_id = 'book-content'
         and (storage.foldername(name))[1] = auth.uid()::text);

drop policy if exists "book-content own insert" on storage.objects;
create policy "book-content own insert" on storage.objects
  for insert to authenticated
  with check (bucket_id = 'book-content'
              and (storage.foldername(name))[1] = auth.uid()::text);

drop policy if exists "book-content own update" on storage.objects;
create policy "book-content own update" on storage.objects
  for update to authenticated
  using (bucket_id = 'book-content'
         and (storage.foldername(name))[1] = auth.uid()::text)
  with check (bucket_id = 'book-content'
              and (storage.foldername(name))[1] = auth.uid()::text);

drop policy if exists "book-content own delete" on storage.objects;
create policy "book-content own delete" on storage.objects
  for delete to authenticated
  using (bucket_id = 'book-content'
         and (storage.foldername(name))[1] = auth.uid()::text);

-- =========================================================
-- Book-Viewer 동기화 스키마 — 도서관(공유) + 내 서재(개인) + 가입 승인
-- Supabase 대시보드 → SQL Editor에 통째로 붙여 넣고 Run.
-- 여러 번 실행해도 안전하다 (if not exists / or replace).
-- 개인 서재만 있던 이전 버전 DB에 그대로 실행하면 데이터를 옮긴다.
--
-- 구조
-- - books     : 올라온 책 한 권 = 한 행. user_id는 올린 사람. is_public이면 도서관에 보인다.
-- - shelf     : 누구의 서재에 어떤 책이 있는지. 서재에서 빼면 removed_at만 남긴다.
-- - progress  : 사람마다 따로인 읽던 위치 (user_id, book_id)
-- - bookmarks : 사람마다 따로인 북마크
-- - members   : 가입 승인 상태. 승인되지 않은 계정은 어떤 행도 보지 못한다.
--
-- 책은 아무도 서재에 두지 않고 도서관에도 없을 때만 지워진다 (deleted_at).
-- 그래서 올린 사람이 도서관에서 내려도 이미 가져간 사람의 서재에는 남는다.
-- =========================================================


-- ---------------------------------------------------------
-- 테이블
-- ---------------------------------------------------------

create table if not exists public.members (
  user_id    uuid primary key references auth.users(id) on delete cascade,
  email      text not null default '',
  status     text not null default 'pending'
             check (status in ('pending', 'approved', 'rejected')),
  is_master  boolean not null default false,
  created_at timestamptz not null default now(),
  decided_at timestamptz
);

create table if not exists public.books (
  id            uuid primary key default gen_random_uuid(),
  user_id       uuid not null default auth.uid() references auth.users(id) on delete cascade,
  title         text not null default '',
  content_hash  text not null,              -- SHA-256(디코딩 문자열의 UTF-8 바이트), 소문자 hex
  text_length   integer not null default 0, -- UTF-16 코드 유닛 수 (C# string.Length = JS String.length)
  storage_path  text,                       -- '{user_id}/{book_id}.txt'. null이면 아직 본문 미업로드
  uploaded_hash text,                       -- Storage에 실제로 올라가 있는 버전의 해시
  is_public     boolean not null default false, -- 도서관에 공개
  deleted_at    timestamptz,                -- tombstone. 물리 삭제 금지
  created_at    timestamptz not null default now(),
  updated_at    timestamptz not null default now()
);

alter table public.books
  add column if not exists is_public boolean not null default false;

create table if not exists public.shelf (
  user_id    uuid not null default auth.uid() references auth.users(id) on delete cascade,
  book_id    uuid not null references public.books(id) on delete cascade,
  added_at   timestamptz not null default now(),
  removed_at timestamptz,                   -- 서재에서 뺌. 다른 기기도 이걸 보고 뺀다
  updated_at timestamptz not null default now(),
  primary key (user_id, book_id)
);

-- 읽던 위치. 스크롤마다 갱신되는 가장 시끄러운 데이터라 books와 분리한다.
-- updated_at은 서버가 아니라 클라이언트가 정한다 (LWW 비교 기준).
create table if not exists public.progress (
  book_id     uuid not null references public.books(id) on delete cascade,
  user_id     uuid not null default auth.uid() references auth.users(id) on delete cascade,
  position    integer not null default 0,
  text_length integer not null default 0,
  device      text not null default '',     -- '이어서 보기' 배너 문구용
  updated_at  timestamptz not null default now(),
  primary key (user_id, book_id)
);

-- 이전 버전은 book_id 하나가 기본 키였다 — 같은 책을 여러 사람이 읽으려면 (user_id, book_id)여야 한다
do $$
begin
  if (select array_length(i.indkey::int2[], 1)
        from pg_index i
       where i.indrelid = 'public.progress'::regclass
         and i.indisprimary) = 1 then
    alter table public.progress drop constraint progress_pkey;
    alter table public.progress add constraint progress_pkey primary key (user_id, book_id);
  end if;
end $$;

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

create index if not exists books_hash_idx
  on public.books (content_hash) where deleted_at is null;

create index if not exists books_storage_path_idx
  on public.books (storage_path);

create index if not exists shelf_book_idx
  on public.shelf (book_id);

create index if not exists bookmarks_book_idx
  on public.bookmarks (book_id);


-- ---------------------------------------------------------
-- 가입 승인
-- 새 계정은 'pending'으로 시작하고, 마스터가 승인해야 무엇이든 보인다.
-- 마스터는 가장 먼저 가입한 계정이다 (이 앱을 처음 만든 사람).
-- ---------------------------------------------------------

create or replace function public.handle_new_user()
returns trigger
language plpgsql
security definer
set search_path = ''
as $$
declare
  v_first boolean := not exists (select 1 from public.members where is_master);
begin
  -- 빈 DB에 처음 가입한 사람이 마스터
  insert into public.members (user_id, email, status, is_master, decided_at)
  values (new.id, coalesce(new.email, ''),
          case when v_first then 'approved' else 'pending' end,
          v_first,
          case when v_first then now() end)
  on conflict (user_id) do nothing;
  return new;
end;
$$;

drop trigger if exists on_auth_user_created on auth.users;
create trigger on_auth_user_created
  after insert on auth.users
  for each row execute function public.handle_new_user();

-- 이미 있던 계정도 members에 넣는다
insert into public.members (user_id, email, created_at)
select u.id, coalesce(u.email, ''), u.created_at
  from auth.users u
on conflict (user_id) do nothing;

-- 마스터가 아직 없으면 가장 먼저 가입한 계정을 마스터로
update public.members m
   set is_master = true, status = 'approved', decided_at = now()
 where not exists (select 1 from public.members where is_master)
   and m.user_id = (select id from auth.users order by created_at limit 1);


create or replace function public.is_approved()
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select exists (select 1 from public.members
                  where user_id = auth.uid() and status = 'approved');
$$;

create or replace function public.is_master()
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select exists (select 1 from public.members
                  where user_id = auth.uid() and is_master and status = 'approved');
$$;

-- 마스터만. 마스터 자신의 상태는 바꾸지 못한다
create or replace function public.set_member_status(
  p_user_id uuid,
  p_status  text)
returns void
language plpgsql
security definer
set search_path = ''
as $$
begin
  if not public.is_master() then
    raise exception 'only the master account can approve members';
  end if;

  if p_status not in ('pending', 'approved', 'rejected') then
    raise exception 'invalid status %', p_status;
  end if;

  update public.members
     set status = p_status, decided_at = now()
   where user_id = p_user_id
     and not is_master;
end;
$$;


-- ---------------------------------------------------------
-- 책을 볼 수 있는가 — 승인된 계정이고, 내가 올렸거나 / 도서관에 있거나 / 내 서재에 있다
-- RLS 정책끼리 서로를 부르며 맴돌지 않도록 security definer로 RLS를 건너뛴다.
-- ---------------------------------------------------------

create or replace function public.can_read_book(p_book_id uuid)
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select public.is_approved() and exists (
    select 1 from public.books b
     where b.id = p_book_id
       and (b.user_id = auth.uid()
            or b.is_public
            or exists (select 1 from public.shelf s
                        where s.book_id = b.id
                          and s.user_id = auth.uid()
                          and s.removed_at is null)));
$$;

-- Storage 경로로 판단 (본문 txt 읽기)
create or replace function public.can_read_content(p_path text)
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select exists (select 1 from public.books b
                  where b.storage_path = p_path
                    and public.can_read_book(b.id));
$$;

-- 아무도 서재에 두지 않고 도서관에도 없어 지워진 책의 본문은 누구든 치울 수 있다
create or replace function public.is_orphaned_content(p_path text)
returns boolean
language sql
stable
security definer
set search_path = ''
as $$
  select public.is_approved()
     and exists (select 1 from public.books b
                  where b.storage_path = p_path and b.deleted_at is not null)
     and not exists (select 1 from public.books b
                      where b.storage_path = p_path and b.deleted_at is null);
$$;


-- ---------------------------------------------------------
-- 서재 · 도서관 조작은 RPC로만 한다 (규칙을 한곳에 모은다)
-- ---------------------------------------------------------

-- 아무도 서재에 두지 않고 도서관에도 없으면 지운다.
-- 지웠다면 본문 경로를 돌려준다 — 부른 쪽이 Storage에서 치운다.
create or replace function public.collect_book(p_book_id uuid)
returns text
language plpgsql
security definer
set search_path = ''
as $$
declare
  v_path text;
begin
  update public.books b
     set deleted_at = now(), updated_at = now()
   where b.id = p_book_id
     and b.deleted_at is null
     and not b.is_public
     and not exists (select 1 from public.shelf s
                      where s.book_id = b.id and s.removed_at is null)
  returning b.storage_path into v_path;

  return v_path;
end;
$$;

revoke all on function public.collect_book(uuid) from public, anon, authenticated;


-- 도서관(또는 내가 올린 책)에서 내 서재로
create or replace function public.add_to_shelf(p_book_id uuid)
returns void
language plpgsql
security definer
set search_path = ''
as $$
begin
  if not public.is_approved() then
    raise exception 'not approved';
  end if;

  if not exists (select 1 from public.books b
                  where b.id = p_book_id
                    and b.deleted_at is null
                    and (b.user_id = auth.uid() or b.is_public)) then
    raise exception 'book not available';
  end if;

  insert into public.shelf (user_id, book_id)
  values (auth.uid(), p_book_id)
  on conflict (user_id, book_id) do update
    set removed_at = null,
        added_at   = case when public.shelf.removed_at is null
                          then public.shelf.added_at else now() end,
        updated_at = now()
    where public.shelf.removed_at is not null;
end;
$$;


-- 내 서재에서 뺀다. 다른 사람 서재와 도서관은 그대로.
-- 지워진 책이면 본문 경로를 돌려준다.
create or replace function public.remove_from_shelf(p_book_id uuid)
returns text
language plpgsql
security definer
set search_path = ''
as $$
begin
  if not public.is_approved() then
    raise exception 'not approved';
  end if;

  update public.shelf
     set removed_at = now(), updated_at = now()
   where user_id = auth.uid()
     and book_id = p_book_id
     and removed_at is null;

  return public.collect_book(p_book_id);
end;
$$;


-- 도서관에 공개 / 도서관에서 삭제 — 올린 사람만.
-- 도서관에서 내려도 이미 가져간 사람의 서재에는 남는다.
create or replace function public.set_book_public(
  p_book_id uuid,
  p_public  boolean)
returns text
language plpgsql
security definer
set search_path = ''
as $$
begin
  if not public.is_approved() then
    raise exception 'not approved';
  end if;

  update public.books
     set is_public = p_public, updated_at = now()
   where id = p_book_id
     and user_id = auth.uid()
     and deleted_at is null;

  if not found then
    raise exception 'only the uploader can change this book';
  end if;

  return case when p_public then null else public.collect_book(p_book_id) end;
end;
$$;


-- 새로 올린 책은 올린 사람의 서재에 바로 들어간다
create or replace function public.handle_new_book()
returns trigger
language plpgsql
security definer
set search_path = ''
as $$
begin
  insert into public.shelf (user_id, book_id)
  values (new.user_id, new.id)
  on conflict (user_id, book_id) do nothing;
  return new;
end;
$$;

drop trigger if exists on_book_created on public.books;
create trigger on_book_created
  after insert on public.books
  for each row execute function public.handle_new_book();

-- 이전 버전에서 올린 책은 올린 사람의 서재로
insert into public.shelf (user_id, book_id, added_at)
select b.user_id, b.id, b.created_at
  from public.books b
 where b.deleted_at is null
on conflict (user_id, book_id) do nothing;


-- ---------------------------------------------------------
-- RLS
-- ---------------------------------------------------------

alter table public.members   enable row level security;
alter table public.books     enable row level security;
alter table public.shelf     enable row level security;
alter table public.progress  enable row level security;
alter table public.bookmarks enable row level security;

-- 자기 행 + 승인된 사람끼리는 서로의 이메일(도서관의 "올린 사람")을 본다. 마스터는 전부.
drop policy if exists "members read" on public.members;
create policy "members read" on public.members
  for select to authenticated
  using (user_id = auth.uid()
         or public.is_master()
         or (status = 'approved' and public.is_approved()));

drop policy if exists "own rows" on public.books;
drop policy if exists "books read" on public.books;
create policy "books read" on public.books
  for select to authenticated
  using (public.can_read_book(id)
         -- 지워진 내 책의 tombstone도 보여야 다른 기기가 뺀다
         or (user_id = auth.uid() and public.is_approved()));

drop policy if exists "books insert" on public.books;
create policy "books insert" on public.books
  for insert to authenticated
  with check (user_id = auth.uid() and public.is_approved());

-- 제목 · 본문 갱신은 올린 사람만.
-- 공개 · 삭제는 다른 사람 서재를 따져야 하므로 RPC로만 — 열 권한으로 막는다.
drop policy if exists "books update" on public.books;
create policy "books update" on public.books
  for update to authenticated
  using (user_id = auth.uid() and public.is_approved())
  with check (user_id = auth.uid());

revoke update on public.books from anon, authenticated;
grant update (title, content_hash, text_length, storage_path, uploaded_hash, updated_at)
  on public.books to authenticated;

drop policy if exists "shelf read" on public.shelf;
create policy "shelf read" on public.shelf
  for select to authenticated
  using (user_id = auth.uid() and public.is_approved());

drop policy if exists "own rows" on public.progress;
create policy "own rows" on public.progress
  for all to authenticated
  using (auth.uid() = user_id and public.is_approved())
  with check (auth.uid() = user_id and public.can_read_book(book_id));

drop policy if exists "own rows" on public.bookmarks;
create policy "own rows" on public.bookmarks
  for all to authenticated
  using (auth.uid() = user_id and public.is_approved())
  with check (auth.uid() = user_id and public.can_read_book(book_id));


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
  on conflict (user_id, book_id) do update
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
declare
  t text;
begin
  foreach t in array array['books', 'shelf', 'progress', 'bookmarks', 'members'] loop
    begin
      execute format('alter publication supabase_realtime add table public.%I', t);
    exception when duplicate_object then null;
    end;
  end loop;
end $$;


-- ---------------------------------------------------------
-- Storage — 본문 txt. 반드시 private.
-- 경로: '{올린 사람 user_id}/{book_id}.txt'
-- 쓰기는 올린 사람 폴더에만, 읽기는 그 책을 볼 수 있는 사람 누구나,
-- 삭제는 책이 지워진 뒤에만 (올린 사람이라도 다른 사람 서재에 있는 본문은 못 지운다).
-- ---------------------------------------------------------

insert into storage.buckets (id, name, public)
values ('book-content', 'book-content', false)
on conflict (id) do update set public = false;

drop policy if exists "book-content own read" on storage.objects;
drop policy if exists "book-content read" on storage.objects;
create policy "book-content read" on storage.objects
  for select to authenticated
  using (bucket_id = 'book-content'
         and ((storage.foldername(name))[1] = auth.uid()::text
              or public.can_read_content(name)
              -- 지울 행은 보여야 지울 수 있다
              or public.is_orphaned_content(name)));

drop policy if exists "book-content own insert" on storage.objects;
create policy "book-content own insert" on storage.objects
  for insert to authenticated
  with check (bucket_id = 'book-content'
              and (storage.foldername(name))[1] = auth.uid()::text
              and public.is_approved());

drop policy if exists "book-content own update" on storage.objects;
create policy "book-content own update" on storage.objects
  for update to authenticated
  using (bucket_id = 'book-content'
         and (storage.foldername(name))[1] = auth.uid()::text)
  with check (bucket_id = 'book-content'
              and (storage.foldername(name))[1] = auth.uid()::text
              and public.is_approved());

drop policy if exists "book-content own delete" on storage.objects;
drop policy if exists "book-content delete" on storage.objects;
create policy "book-content delete" on storage.objects
  for delete to authenticated
  using (bucket_id = 'book-content'
         and public.is_orphaned_content(name));

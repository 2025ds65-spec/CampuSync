CREATE TABLE IF NOT EXISTS accounts (
    id UUID PRIMARY KEY,
    email TEXT NOT NULL UNIQUE,
    registration_number TEXT UNIQUE,
    username TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    department_name TEXT NOT NULL,
    password_hash TEXT,
    is_demo BOOLEAN NOT NULL DEFAULT FALSE,
    is_admin_created BOOLEAN NOT NULL DEFAULT FALSE,
    role TEXT NOT NULL DEFAULT 'student'
        CHECK (role IN ('student', 'authority', 'society', 'admin')),
    is_verified BOOLEAN NOT NULL DEFAULT FALSE,
    can_announce BOOLEAN NOT NULL DEFAULT FALSE,
    can_view_leaderboard BOOLEAN NOT NULL DEFAULT FALSE,
    is_blocked BOOLEAN NOT NULL DEFAULT FALSE,
    banned_until TIMESTAMPTZ,
    bio TEXT NOT NULL DEFAULT '',
    avatar_url TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT accounts_student_domain_check CHECK (
        role <> 'student'
        OR is_demo
        OR is_admin_created
        OR (
            email LIKE '%@student.uet.edu.pk'
            AND registration_number IS NOT NULL
        )
    )
);

ALTER TABLE accounts DROP CONSTRAINT IF EXISTS accounts_role_check;
ALTER TABLE accounts ADD CONSTRAINT accounts_role_check
    CHECK (role IN ('student', 'authority', 'society', 'admin'));

ALTER TABLE accounts ADD COLUMN IF NOT EXISTS can_announce BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE accounts ADD COLUMN IF NOT EXISTS can_view_leaderboard BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE accounts ADD COLUMN IF NOT EXISTS banned_until TIMESTAMPTZ;
ALTER TABLE accounts ADD COLUMN IF NOT EXISTS password_hash TEXT;
ALTER TABLE accounts ADD COLUMN IF NOT EXISTS is_demo BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE accounts ADD COLUMN IF NOT EXISTS is_admin_created BOOLEAN NOT NULL DEFAULT FALSE;

DO $$
DECLARE existing_check RECORD;
BEGIN
    FOR existing_check IN
        SELECT conname
          FROM pg_constraint
         WHERE conrelid = 'accounts'::regclass
           AND contype = 'c'
           AND pg_get_constraintdef(oid) LIKE '%student.uet.edu.pk%'
    LOOP
        EXECUTE format('ALTER TABLE accounts DROP CONSTRAINT %I', existing_check.conname);
    END LOOP;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
         WHERE conrelid = 'accounts'::regclass
           AND conname = 'accounts_student_domain_check'
    ) THEN
        ALTER TABLE accounts
            ADD CONSTRAINT accounts_student_domain_check CHECK (
                role <> 'student'
                OR is_demo
                OR is_admin_created
                OR (
                    email LIKE '%@student.uet.edu.pk'
                    AND registration_number IS NOT NULL
                )
            );
    END IF;
END;
$$;

CREATE TABLE IF NOT EXISTS society_profiles (
    account_id UUID PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    slug TEXT NOT NULL,
    society_type TEXT NOT NULL DEFAULT 'General',
    description TEXT NOT NULL DEFAULT '',
    website_url TEXT,
    contact_email TEXT,
    status TEXT NOT NULL DEFAULT 'active'
        CHECK (status IN ('active', 'suspended', 'archived')),
    can_publish_without_review BOOLEAN NOT NULL DEFAULT FALSE,
    verified_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    verified_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE UNIQUE INDEX IF NOT EXISTS ux_society_profiles_slug
    ON society_profiles (lower(slug));

CREATE TABLE IF NOT EXISTS society_memberships (
    society_account_id UUID NOT NULL REFERENCES society_profiles(account_id) ON DELETE CASCADE,
    member_account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    member_role TEXT NOT NULL CHECK (member_role IN ('owner', 'editor', 'event_manager', 'viewer')),
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    granted_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (society_account_id, member_account_id)
);
CREATE INDEX IF NOT EXISTS ix_society_memberships_member
    ON society_memberships (member_account_id, is_active, society_account_id);

CREATE TABLE IF NOT EXISTS society_membership_audit (
    id UUID PRIMARY KEY,
    society_account_id UUID REFERENCES society_profiles(account_id) ON DELETE SET NULL,
    member_account_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    action TEXT NOT NULL CHECK (action IN ('added', 'role_changed', 'removed')),
    member_role TEXT,
    changed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    changed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO society_profiles (account_id, slug, society_type, description, contact_email)
SELECT a.id,
       lower(regexp_replace(a.username, '[^a-zA-Z0-9]+', '-', 'g')) || '-' || left(a.id::text, 8),
       'General', a.bio, a.email
  FROM accounts a
 WHERE a.role = 'society'
ON CONFLICT (account_id) DO NOTHING;

INSERT INTO society_memberships (society_account_id, member_account_id, member_role, granted_by)
SELECT account_id, account_id, 'owner', account_id FROM society_profiles
ON CONFLICT (society_account_id, member_account_id) DO NOTHING;

CREATE OR REPLACE FUNCTION campussync_society_can(
    actor_id UUID,
    society_id UUID,
    requested_action TEXT
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT EXISTS (
        SELECT 1
          FROM society_profiles profile
          JOIN society_memberships membership
            ON membership.society_account_id = profile.account_id
          JOIN accounts actor ON actor.id = membership.member_account_id
         WHERE profile.account_id = society_id
           AND profile.status = 'active'
           AND membership.member_account_id = actor_id
           AND membership.is_active
           AND actor.is_verified AND NOT actor.is_blocked
           AND (actor.banned_until IS NULL OR actor.banned_until <= NOW())
           AND CASE requested_action
               WHEN 'profile.edit' THEN membership.member_role = 'owner'
               WHEN 'members.manage' THEN membership.member_role = 'owner'
               WHEN 'post.publish' THEN membership.member_role IN ('owner', 'editor')
               WHEN 'event.manage' THEN membership.member_role IN ('owner', 'event_manager')
               ELSE FALSE
           END
    );
$$;

CREATE TABLE IF NOT EXISTS authority_accounts (
    account_id UUID PRIMARY KEY REFERENCES accounts(id) ON DELETE CASCADE,
    authority_level INTEGER NOT NULL,
    department_name TEXT NOT NULL,
    parent_account_id UUID REFERENCES authority_accounts(account_id),
    is_team BOOLEAN NOT NULL DEFAULT FALSE
);

ALTER TABLE authority_accounts ADD COLUMN IF NOT EXISTS is_team BOOLEAN NOT NULL DEFAULT FALSE;

CREATE TABLE IF NOT EXISTS authority_team_memberships (
    team_account_id UUID NOT NULL REFERENCES authority_accounts(account_id) ON DELETE CASCADE,
    member_account_id UUID NOT NULL REFERENCES authority_accounts(account_id) ON DELETE CASCADE,
    granted_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (team_account_id, member_account_id),
    CHECK (team_account_id <> member_account_id)
);
CREATE INDEX IF NOT EXISTS ix_authority_team_memberships_member
    ON authority_team_memberships (member_account_id, team_account_id);
CREATE TABLE IF NOT EXISTS authority_team_membership_audit (
    id UUID PRIMARY KEY,
    team_account_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    member_account_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    action TEXT NOT NULL CHECK (action IN ('added', 'removed')),
    changed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    changed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
CREATE INDEX IF NOT EXISTS ix_authority_team_membership_audit_team_changed
    ON authority_team_membership_audit (team_account_id, changed_at DESC);

CREATE TABLE IF NOT EXISTS complaint_routes (
    category TEXT PRIMARY KEY,
    authority_id UUID NOT NULL REFERENCES authority_accounts(account_id) ON DELETE RESTRICT,
    backup_authority_id UUID REFERENCES authority_accounts(account_id) ON DELETE RESTRICT,
    is_active BOOLEAN NOT NULL DEFAULT TRUE,
    acknowledgement_days INTEGER NOT NULL DEFAULT 2 CHECK (acknowledgement_days > 0),
    response_days INTEGER NOT NULL DEFAULT 5 CHECK (response_days > 0),
    updated_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE complaint_routes
    ADD COLUMN IF NOT EXISTS backup_authority_id UUID REFERENCES authority_accounts(account_id) ON DELETE RESTRICT;
ALTER TABLE complaint_routes
    ADD COLUMN IF NOT EXISTS is_active BOOLEAN NOT NULL DEFAULT TRUE;
ALTER TABLE complaint_routes
    ADD COLUMN IF NOT EXISTS response_days INTEGER NOT NULL DEFAULT 5;
ALTER TABLE complaint_routes
    ADD COLUMN IF NOT EXISTS acknowledgement_days INTEGER NOT NULL DEFAULT 2;

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
         WHERE conrelid = 'complaint_routes'::regclass
           AND conname = 'complaint_routes_response_days_check'
    ) THEN
        ALTER TABLE complaint_routes
            ADD CONSTRAINT complaint_routes_response_days_check CHECK (response_days > 0);
    END IF;
END;
$$;

CREATE TABLE IF NOT EXISTS complaint_route_history (
    id UUID PRIMARY KEY,
    category TEXT NOT NULL,
    previous_authority_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    new_authority_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    previous_backup_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    new_backup_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    changed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    reason TEXT NOT NULL DEFAULT 'Legacy route migration.',
    changed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_complaint_route_history_category_changed
    ON complaint_route_history (lower(category), changed_at DESC);

CREATE TABLE IF NOT EXISTS authority_permission_grants (
    id UUID PRIMARY KEY,
    account_id UUID NOT NULL REFERENCES authority_accounts(account_id) ON DELETE CASCADE,
    permission_key TEXT NOT NULL CHECK (permission_key IN (
        'complaint.view_assigned', 'complaint.view_department', 'complaint.view_branch',
        'complaint.update_assigned', 'complaint.reassign_department',
        'complaint.merge_assigned', 'complaint.view_sensitive',
        'announcement.publish', 'leaderboard.view', 'analytics.view_branch'
    )),
    scope_type TEXT NOT NULL CHECK (scope_type IN ('assigned', 'department', 'branch', 'global')),
    scope_department TEXT,
    granted_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CONSTRAINT authority_permission_scope_check CHECK (
        (scope_type = 'department' AND scope_department IS NOT NULL AND btrim(scope_department) <> '')
        OR (scope_type <> 'department' AND scope_department IS NULL)
    ),
    CONSTRAINT authority_permission_key_scope_check CHECK (
        (permission_key = 'complaint.view_assigned' AND scope_type = 'assigned')
        OR (permission_key = 'complaint.view_department' AND scope_type = 'department')
        OR (permission_key = 'complaint.view_branch' AND scope_type = 'branch')
        OR (permission_key IN ('complaint.update_assigned', 'complaint.merge_assigned')
            AND scope_type = 'assigned')
        OR (permission_key = 'complaint.reassign_department'
            AND scope_type IN ('department', 'branch'))
        OR (permission_key = 'complaint.view_sensitive'
            AND scope_type IN ('assigned', 'department', 'branch'))
        OR (permission_key IN ('announcement.publish', 'leaderboard.view')
            AND scope_type = 'global')
        OR (permission_key = 'analytics.view_branch' AND scope_type IN ('branch', 'global'))
    ),
    UNIQUE (account_id, permission_key, scope_type, scope_department)
);

CREATE INDEX IF NOT EXISTS ix_authority_permission_grants_account_key
    ON authority_permission_grants (account_id, permission_key);
CREATE UNIQUE INDEX IF NOT EXISTS ux_authority_permission_grants_scope
    ON authority_permission_grants (
        account_id, permission_key, scope_type, COALESCE(scope_department, '')
    );

CREATE TABLE IF NOT EXISTS authority_permission_audit (
    id UUID PRIMARY KEY,
    source_grant_id UUID,
    account_id UUID REFERENCES authority_accounts(account_id) ON DELETE SET NULL,
    permission_key TEXT NOT NULL,
    scope_type TEXT NOT NULL,
    scope_department TEXT,
    action TEXT NOT NULL CHECK (action IN ('granted', 'revoked')),
    changed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    changed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE UNIQUE INDEX IF NOT EXISTS ux_authority_permission_audit_grant_action
    ON authority_permission_audit (source_grant_id, action)
    WHERE source_grant_id IS NOT NULL;
CREATE INDEX IF NOT EXISTS ix_authority_permission_audit_account_changed
    ON authority_permission_audit (account_id, changed_at DESC);

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
         WHERE conrelid = 'authority_permission_grants'::regclass
           AND conname = 'authority_permission_key_scope_check'
    ) THEN
        ALTER TABLE authority_permission_grants
            ADD CONSTRAINT authority_permission_key_scope_check CHECK (
                (permission_key = 'complaint.view_assigned' AND scope_type = 'assigned')
                OR (permission_key = 'complaint.view_department' AND scope_type = 'department')
                OR (permission_key = 'complaint.view_branch' AND scope_type = 'branch')
                OR (permission_key IN ('complaint.update_assigned', 'complaint.merge_assigned')
                    AND scope_type = 'assigned')
                OR (permission_key = 'complaint.reassign_department'
                    AND scope_type IN ('department', 'branch'))
                OR (permission_key = 'complaint.view_sensitive'
                    AND scope_type IN ('assigned', 'department', 'branch'))
                OR (permission_key IN ('announcement.publish', 'leaderboard.view')
                    AND scope_type = 'global')
                OR (permission_key = 'analytics.view_branch' AND scope_type IN ('branch', 'global'))
            ) NOT VALID;
    END IF;
END;
$$;

INSERT INTO authority_permission_grants (
    id, account_id, permission_key, scope_type
)
SELECT gen_random_uuid(), a.id, 'announcement.publish', 'global'
  FROM accounts a
  JOIN authority_accounts aa ON aa.account_id = a.id
 WHERE a.can_announce
ON CONFLICT DO NOTHING;

INSERT INTO authority_permission_grants (
    id, account_id, permission_key, scope_type
)
SELECT gen_random_uuid(), a.id, 'leaderboard.view', 'global'
  FROM accounts a
  JOIN authority_accounts aa ON aa.account_id = a.id
 WHERE a.can_view_leaderboard
ON CONFLICT DO NOTHING;

INSERT INTO authority_permission_audit (
    id, source_grant_id, account_id, permission_key, scope_type,
    scope_department, action, changed_by, changed_at
)
SELECT gen_random_uuid(), g.id, g.account_id, g.permission_key, g.scope_type,
       g.scope_department, 'granted', g.granted_by, g.created_at
  FROM authority_permission_grants g
 WHERE NOT EXISTS (
     SELECT 1 FROM authority_permission_audit audit
      WHERE audit.source_grant_id = g.id AND audit.action = 'granted'
 );

CREATE TABLE IF NOT EXISTS email_verification_codes (
    id UUID PRIMARY KEY,
    email TEXT NOT NULL,
    code_hash TEXT NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL,
    consumed_at TIMESTAMPTZ,
    attempts INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE email_verification_codes ADD COLUMN IF NOT EXISTS attempts INTEGER NOT NULL DEFAULT 0;

CREATE INDEX IF NOT EXISTS ix_email_verification_email_expiry
    ON email_verification_codes (email, expires_at DESC)
    WHERE consumed_at IS NULL;

CREATE TABLE IF NOT EXISTS email_delivery_failures (
    id UUID PRIMARY KEY,
    recipient_hash TEXT NOT NULL,
    purpose TEXT NOT NULL CHECK (purpose IN ('signup', 'password_reset')),
    attempts INTEGER NOT NULL CHECK (attempts > 0),
    failure_type TEXT NOT NULL,
    failed_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_email_delivery_failures_failed_at
    ON email_delivery_failures (failed_at DESC);

CREATE TABLE IF NOT EXISTS auth_sessions (
    token_hash TEXT PRIMARY KEY,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    expires_at TIMESTAMPTZ NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_auth_sessions_account_expiry
    ON auth_sessions (account_id, expires_at);

CREATE TABLE IF NOT EXISTS refresh_tokens (
    token_hash TEXT PRIMARY KEY,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    expires_at TIMESTAMPTZ NOT NULL,
    revoked_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_refresh_tokens_account_expiry
    ON refresh_tokens (account_id, expires_at)
    WHERE revoked_at IS NULL;

CREATE TABLE IF NOT EXISTS posts (
    id UUID PRIMARY KEY,
    author_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    created_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    author_display_name TEXT NOT NULL,
    department_name TEXT NOT NULL,
    post_type TEXT NOT NULL CHECK (post_type IN ('question', 'complaint', 'announcement', 'event', 'society_update')),
    title TEXT NOT NULL,
    body TEXT NOT NULL,
    category TEXT NOT NULL DEFAULT '',
    status TEXT NOT NULL DEFAULT 'posted'
        CHECK (status IN ('posted', 'working', 'resolved', 'discussion', 'pending_approval')),
    visibility TEXT NOT NULL DEFAULT 'private'
        CHECK (visibility IN ('private', 'public')),
    is_urgent BOOLEAN NOT NULL DEFAULT FALSE,
    is_sensitive BOOLEAN NOT NULL DEFAULT FALSE,
    priority TEXT NOT NULL DEFAULT 'medium'
        CHECK (priority IN ('low', 'medium', 'high')),
    is_official BOOLEAN NOT NULL DEFAULT FALSE,
    is_removed BOOLEAN NOT NULL DEFAULT FALSE,
    is_deleted_by_author BOOLEAN NOT NULL DEFAULT FALSE,
    media_urls TEXT[] NOT NULL DEFAULT '{}',
    resolution_media_urls TEXT[] NOT NULL DEFAULT '{}',
    merged_group_id UUID,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    resolved_at TIMESTAMPTZ,
    CHECK (NOT is_official OR post_type = 'announcement')
);

ALTER TABLE posts DROP CONSTRAINT IF EXISTS posts_status_check;
ALTER TABLE posts ADD CONSTRAINT posts_status_check
    CHECK (status IN (
        'posted', 'working', 'awaiting_student', 'resolved', 'discussion', 'pending_approval'
    ));

ALTER TABLE posts DROP CONSTRAINT IF EXISTS posts_post_type_check;
ALTER TABLE posts ADD CONSTRAINT posts_post_type_check
    CHECK (post_type IN ('question', 'complaint', 'announcement', 'event', 'society_update'));
ALTER TABLE posts ADD COLUMN IF NOT EXISTS created_by UUID REFERENCES accounts(id) ON DELETE SET NULL;
UPDATE posts SET created_by = author_id WHERE created_by IS NULL;

ALTER TABLE posts ADD COLUMN IF NOT EXISTS is_sensitive BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE posts ADD COLUMN IF NOT EXISTS is_removed BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE posts ADD COLUMN IF NOT EXISTS is_deleted_by_author BOOLEAN NOT NULL DEFAULT FALSE;
ALTER TABLE posts ADD COLUMN IF NOT EXISTS priority TEXT NOT NULL DEFAULT 'medium';
ALTER TABLE posts ADD COLUMN IF NOT EXISTS resolved_at TIMESTAMPTZ;
ALTER TABLE posts DROP CONSTRAINT IF EXISTS posts_priority_check;
ALTER TABLE posts ADD CONSTRAINT posts_priority_check
    CHECK (priority IN ('low', 'medium', 'high'));
UPDATE posts
   SET resolved_at = updated_at
 WHERE post_type = 'complaint' AND status = 'resolved' AND resolved_at IS NULL;

CREATE INDEX IF NOT EXISTS ix_posts_feed
    ON posts (is_official DESC, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_posts_complaint_category
    ON posts (category, created_at DESC)
    WHERE post_type = 'complaint';
CREATE INDEX IF NOT EXISTS ix_posts_complaint_status_created
    ON posts (status, created_at DESC)
    WHERE post_type = 'complaint';
CREATE INDEX IF NOT EXISTS ix_posts_author_created
    ON posts (author_id, created_at DESC)
    WHERE author_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS complaint_quota_entries (
    post_id UUID PRIMARY KEY,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_complaint_quota_account_month
    ON complaint_quota_entries (account_id, created_at);
CREATE INDEX IF NOT EXISTS ix_posts_merged_group
    ON posts (merged_group_id)
    WHERE merged_group_id IS NOT NULL;

CREATE TABLE IF NOT EXISTS follows (
    follower_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    followed_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (follower_id, followed_id),
    CHECK (follower_id <> followed_id)
);

CREATE INDEX IF NOT EXISTS ix_follows_followed_created
    ON follows (followed_id, created_at DESC);

CREATE TABLE IF NOT EXISTS saved_posts (
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (account_id, post_id)
);

CREATE INDEX IF NOT EXISTS ix_saved_posts_account_created
    ON saved_posts (account_id, created_at DESC);

CREATE TABLE IF NOT EXISTS complaint_groups (
    id UUID PRIMARY KEY,
    canonical_post_id UUID REFERENCES posts(id) ON DELETE SET NULL,
    merge_source TEXT NOT NULL CHECK (merge_source IN ('system', 'admin')),
    status TEXT NOT NULL DEFAULT 'posted'
        CHECK (status IN ('posted', 'working', 'resolved')),
    resolution_media_urls TEXT[] NOT NULL DEFAULT '{}',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE complaint_groups DROP CONSTRAINT IF EXISTS complaint_groups_status_check;
ALTER TABLE complaint_groups ADD CONSTRAINT complaint_groups_status_check
    CHECK (status IN ('posted', 'working', 'awaiting_student', 'resolved'));

DO $$
BEGIN
    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'fk_posts_complaint_group'
          AND conrelid = 'posts'::regclass
    ) THEN
        ALTER TABLE posts
            ADD CONSTRAINT fk_posts_complaint_group
            FOREIGN KEY (merged_group_id) REFERENCES complaint_groups(id) ON DELETE SET NULL;
    END IF;
END;
$$;

CREATE TABLE IF NOT EXISTS complaint_group_members (
    group_id UUID NOT NULL REFERENCES complaint_groups(id) ON DELETE CASCADE,
    post_id UUID NOT NULL UNIQUE REFERENCES posts(id) ON DELETE CASCADE,
    PRIMARY KEY (group_id, post_id)
);

CREATE TABLE IF NOT EXISTS complaint_merge_events (
    id UUID PRIMARY KEY,
    group_id UUID REFERENCES complaint_groups(id) ON DELETE SET NULL,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    action TEXT NOT NULL CHECK (action IN ('merged', 'unmerged', 'canonical_changed')),
    actor_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    reason TEXT NOT NULL DEFAULT 'Legacy merge history.',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_complaint_merge_events_group_created
    ON complaint_merge_events (group_id, created_at);

INSERT INTO complaint_merge_events (id, group_id, post_id, action, reason)
SELECT gen_random_uuid(), gm.group_id, gm.post_id, 'merged', 'Legacy complaint group migration.'
  FROM complaint_group_members gm
 WHERE NOT EXISTS (
     SELECT 1 FROM complaint_merge_events e
      WHERE e.group_id = gm.group_id AND e.post_id = gm.post_id AND e.action = 'merged'
 );

CREATE OR REPLACE FUNCTION sync_complaint_group_state()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    UPDATE posts
       SET status = NEW.status,
           resolution_media_urls = NEW.resolution_media_urls,
           updated_at = NOW()
     WHERE merged_group_id = NEW.id
       AND (status IS DISTINCT FROM NEW.status
            OR resolution_media_urls IS DISTINCT FROM NEW.resolution_media_urls);
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_sync_complaint_group_state ON complaint_groups;
CREATE TRIGGER trg_sync_complaint_group_state
AFTER UPDATE OF status, resolution_media_urls ON complaint_groups
FOR EACH ROW
WHEN (OLD.status IS DISTINCT FROM NEW.status
   OR OLD.resolution_media_urls IS DISTINCT FROM NEW.resolution_media_urls)
EXECUTE FUNCTION sync_complaint_group_state();

CREATE TABLE IF NOT EXISTS complaint_updates (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    author_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    body TEXT NOT NULL,
    media_urls TEXT[] NOT NULL DEFAULT '{}',
    is_group_shared BOOLEAN NOT NULL DEFAULT FALSE,
    is_internal BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);
ALTER TABLE complaint_updates ADD COLUMN IF NOT EXISTS is_internal BOOLEAN NOT NULL DEFAULT FALSE;

CREATE TABLE IF NOT EXISTS complaint_action_history (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    actor_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    action_type TEXT NOT NULL CHECK (action_type IN (
        'status_changed', 'priority_changed', 'category_changed', 'assignment_changed',
        'escalated', 'internal_note', 'reopened', 'handler_claimed', 'handler_released',
        'student_replied'
    )),
    old_value TEXT,
    new_value TEXT,
    note TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE complaint_action_history
    DROP CONSTRAINT IF EXISTS complaint_action_history_action_type_check;
ALTER TABLE complaint_action_history
    ADD CONSTRAINT complaint_action_history_action_type_check
    CHECK (action_type IN (
        'status_changed', 'priority_changed', 'category_changed', 'assignment_changed',
        'escalated', 'internal_note', 'reopened', 'handler_claimed', 'handler_released',
        'student_replied'
    ));

CREATE INDEX IF NOT EXISTS ix_complaint_action_history_post_created
    ON complaint_action_history (post_id, created_at DESC);

ALTER TABLE complaint_updates
    ADD COLUMN IF NOT EXISTS is_group_shared BOOLEAN NOT NULL DEFAULT FALSE;

UPDATE complaint_updates update_row
   SET is_group_shared = TRUE
 WHERE NOT update_row.is_group_shared
   AND EXISTS (
       SELECT 1
         FROM complaint_group_members gm
         JOIN complaint_group_members other_gm
           ON other_gm.group_id = gm.group_id
          AND other_gm.post_id <> gm.post_id
         JOIN complaint_updates other_update
           ON other_update.post_id = other_gm.post_id
          AND other_update.author_id IS NOT DISTINCT FROM update_row.author_id
          AND other_update.body = update_row.body
        WHERE gm.post_id = update_row.post_id
   );

CREATE TABLE IF NOT EXISTS post_comments (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    author_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    author_display_name TEXT NOT NULL,
    body TEXT NOT NULL,
    is_hidden BOOLEAN NOT NULL DEFAULT FALSE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE post_comments ADD COLUMN IF NOT EXISTS is_hidden BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX IF NOT EXISTS ix_post_comments_post_created
    ON post_comments (post_id, created_at);

CREATE TABLE IF NOT EXISTS post_views (
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    viewed_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (account_id, post_id)
);

CREATE TABLE IF NOT EXISTS media_assets (
    id UUID PRIMARY KEY,
    owner_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    storage_key TEXT NOT NULL UNIQUE,
    content_type TEXT NOT NULL CHECK (
        content_type IN ('image/jpeg', 'image/png', 'image/webp', 'video/mp4', 'video/quicktime')
    ),
    byte_length BIGINT NOT NULL CHECK (byte_length > 0),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS media_upload_sessions (
    id UUID PRIMARY KEY,
    owner_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    file_name TEXT NOT NULL,
    content_type TEXT NOT NULL CHECK (
        content_type IN ('image/jpeg', 'image/png', 'image/webp', 'video/mp4', 'video/quicktime')
    ),
    total_bytes BIGINT NOT NULL CHECK (total_bytes > 0 AND total_bytes <= 104857600),
    expected_sha256 TEXT NOT NULL CHECK (expected_sha256 ~ '^[0-9a-f]{64}$'),
    current_offset BIGINT NOT NULL DEFAULT 0 CHECK (current_offset >= 0),
    chunk_size INTEGER NOT NULL DEFAULT 1048576 CHECK (chunk_size = 1048576),
    status TEXT NOT NULL DEFAULT 'uploading'
        CHECK (status IN ('uploading', 'completed')),
    media_id UUID,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    expires_at TIMESTAMPTZ NOT NULL,
    CHECK (current_offset <= total_bytes),
    CHECK (status <> 'completed' OR media_id IS NOT NULL),
    CONSTRAINT media_upload_sessions_media_id_fkey
        FOREIGN KEY (media_id) REFERENCES media_assets(id) ON DELETE CASCADE
);

ALTER TABLE media_upload_sessions
    DROP CONSTRAINT IF EXISTS media_upload_sessions_media_id_fkey;
ALTER TABLE media_upload_sessions
    ADD CONSTRAINT media_upload_sessions_media_id_fkey
    FOREIGN KEY (media_id) REFERENCES media_assets(id) ON DELETE CASCADE;

CREATE INDEX IF NOT EXISTS ix_media_upload_sessions_expiry
    ON media_upload_sessions (expires_at);

CREATE TABLE IF NOT EXISTS post_media (
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    media_id UUID NOT NULL REFERENCES media_assets(id) ON DELETE RESTRICT,
    media_kind TEXT NOT NULL CHECK (media_kind IN ('post', 'resolution')),
    ordinal INTEGER NOT NULL DEFAULT 0,
    is_group_shared BOOLEAN NOT NULL DEFAULT FALSE,
    PRIMARY KEY (post_id, media_id, media_kind)
);

ALTER TABLE post_media
    ADD COLUMN IF NOT EXISTS is_group_shared BOOLEAN NOT NULL DEFAULT FALSE;

CREATE INDEX IF NOT EXISTS ix_post_media_media_id ON post_media (media_id);

UPDATE post_media pm
   SET is_group_shared = TRUE
 WHERE pm.media_kind = 'resolution'
   AND NOT pm.is_group_shared
   AND EXISTS (
       SELECT 1
         FROM complaint_group_members gm
         JOIN complaint_group_members other_gm
           ON other_gm.group_id = gm.group_id
          AND other_gm.post_id <> gm.post_id
         JOIN post_media other_pm
           ON other_pm.post_id = other_gm.post_id
          AND other_pm.media_id = pm.media_id
          AND other_pm.media_kind = 'resolution'
        WHERE gm.post_id = pm.post_id
   );

CREATE TABLE IF NOT EXISTS post_interactions (
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    interaction_type TEXT NOT NULL CHECK (interaction_type IN ('like', 'severity', 'comment')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (account_id, post_id, interaction_type)
);

CREATE TABLE IF NOT EXISTS post_reshares (
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (account_id, post_id)
);

CREATE INDEX IF NOT EXISTS ix_post_reshares_post_created
    ON post_reshares (post_id, created_at DESC);

CREATE TABLE IF NOT EXISTS post_reports (
    id UUID PRIMARY KEY,
    reporter_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    reason TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending'
        CHECK (status IN ('pending', 'reviewed', 'actioned', 'dismissed')),
    admin_notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reviewed_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_post_reports_queue
    ON post_reports (status, created_at DESC);
CREATE UNIQUE INDEX IF NOT EXISTS ux_post_reports_reporter_post
    ON post_reports (reporter_id, post_id);

CREATE TABLE IF NOT EXISTS comment_reports (
    id UUID PRIMARY KEY,
    reporter_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    comment_id UUID NOT NULL REFERENCES post_comments(id) ON DELETE CASCADE,
    reason TEXT NOT NULL,
    status TEXT NOT NULL DEFAULT 'pending'
        CHECK (status IN ('pending', 'actioned', 'dismissed')),
    admin_notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reviewed_at TIMESTAMPTZ
);

CREATE INDEX IF NOT EXISTS ix_comment_reports_queue
    ON comment_reports (status, created_at DESC);
CREATE UNIQUE INDEX IF NOT EXISTS ux_comment_reports_reporter_comment
    ON comment_reports (reporter_id, comment_id);

CREATE TABLE IF NOT EXISTS authority_assignments (
    post_id UUID PRIMARY KEY REFERENCES posts(id) ON DELETE CASCADE,
    authority_id UUID NOT NULL REFERENCES accounts(id) ON DELETE RESTRICT,
    assigned_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    handler_account_id UUID REFERENCES accounts(id) ON DELETE SET NULL
);
ALTER TABLE authority_assignments
    ADD COLUMN IF NOT EXISTS handler_account_id UUID REFERENCES accounts(id) ON DELETE SET NULL;

CREATE TABLE IF NOT EXISTS complaint_assignment_history (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    from_authority_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    to_authority_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    changed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    source TEXT NOT NULL CHECK (source IN (
        'legacy', 'category_route', 'student_tag', 'admin', 'authority_reassign', 'escalation',
        'return_to_owner', 'canonical_transfer'
    )),
    reason TEXT NOT NULL,
    assigned_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    ended_at TIMESTAMPTZ
);

ALTER TABLE complaint_assignment_history
    DROP CONSTRAINT IF EXISTS complaint_assignment_history_source_check;
ALTER TABLE complaint_assignment_history
    ADD CONSTRAINT complaint_assignment_history_source_check CHECK (source IN (
        'legacy', 'category_route', 'student_tag', 'admin', 'authority_reassign', 'escalation',
        'return_to_owner', 'canonical_transfer'
    ));

CREATE INDEX IF NOT EXISTS ix_complaint_assignment_history_post
    ON complaint_assignment_history (post_id, assigned_at DESC);

INSERT INTO complaint_assignment_history (
    id, post_id, to_authority_id, source, reason, assigned_at
)
SELECT gen_random_uuid(), aa.post_id, aa.authority_id, 'legacy',
       'Legacy current assignment migration.', aa.assigned_at
  FROM authority_assignments aa
 WHERE NOT EXISTS (
     SELECT 1 FROM complaint_assignment_history h
      WHERE h.post_id = aa.post_id AND h.to_authority_id = aa.authority_id
        AND h.ended_at IS NULL
 );

INSERT INTO complaint_route_history (
    id, category, new_authority_id, new_backup_id, reason, changed_at
)
SELECT gen_random_uuid(), cr.category, cr.authority_id, cr.backup_authority_id,
       'Legacy route migration.', cr.updated_at
  FROM complaint_routes cr
 WHERE NOT EXISTS (
     SELECT 1 FROM complaint_route_history h
      WHERE lower(h.category) = lower(cr.category)
 );

CREATE TABLE IF NOT EXISTS post_authority_tags (
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    authority_id UUID NOT NULL REFERENCES authority_accounts(account_id) ON DELETE RESTRICT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (post_id, authority_id)
);

CREATE TABLE IF NOT EXISTS complaint_escalations (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    from_authority_id UUID REFERENCES accounts(id) ON DELETE SET NULL,
    to_authority_id UUID NOT NULL REFERENCES accounts(id) ON DELETE RESTRICT,
    escalated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    reason TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS authority_notifications (
    id UUID PRIMARY KEY,
    authority_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    notification_type TEXT NOT NULL
        CHECK (notification_type IN ('new_complaint', 'escalation', 'student_reply')),
    read_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE authority_notifications
    DROP CONSTRAINT IF EXISTS authority_notifications_notification_type_check;
ALTER TABLE authority_notifications
    ADD CONSTRAINT authority_notifications_notification_type_check
    CHECK (notification_type IN (
        'new_complaint', 'tagged_complaint', 'escalation', 'student_reply',
        'complaint_reopened', 'tagged_reopened'
    ));

CREATE UNIQUE INDEX IF NOT EXISTS ix_authority_notifications_unique
    ON authority_notifications (authority_id, post_id, notification_type);

CREATE INDEX IF NOT EXISTS ix_authority_notifications_unread
    ON authority_notifications (authority_id, created_at DESC)
    WHERE read_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_authority_notifications_page
    ON authority_notifications (authority_id, created_at DESC, id DESC);

CREATE OR REPLACE FUNCTION campussync_fanout_team_notification()
RETURNS TRIGGER
LANGUAGE plpgsql
AS $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM authority_accounts
         WHERE account_id = NEW.authority_id AND is_team
    ) THEN
        INSERT INTO authority_notifications (
            id, authority_id, post_id, notification_type, read_at, created_at
        )
        SELECT gen_random_uuid(), membership.member_account_id,
               NEW.post_id, NEW.notification_type, NULL, NEW.created_at
          FROM authority_team_memberships membership
         WHERE membership.team_account_id = NEW.authority_id
        ON CONFLICT (authority_id, post_id, notification_type)
        DO UPDATE SET read_at = NULL, created_at = EXCLUDED.created_at;
    END IF;
    RETURN NEW;
END;
$$;

DROP TRIGGER IF EXISTS trg_authority_notification_team_fanout ON authority_notifications;
CREATE TRIGGER trg_authority_notification_team_fanout
AFTER INSERT ON authority_notifications
FOR EACH ROW EXECUTE FUNCTION campussync_fanout_team_notification();

CREATE TABLE IF NOT EXISTS user_notifications (
    id UUID PRIMARY KEY,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID REFERENCES posts(id) ON DELETE CASCADE,
    notification_type TEXT NOT NULL
        CHECK (notification_type IN (
            'complaint_update', 'comment', 'announcement', 'event_update', 'event_reminder',
            'society_post'
        )),
    body TEXT NOT NULL,
    read_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_user_notifications_unread
    ON user_notifications (account_id, created_at DESC)
    WHERE read_at IS NULL;
CREATE INDEX IF NOT EXISTS ix_user_notifications_page
    ON user_notifications (account_id, created_at DESC, id DESC);

ALTER TABLE user_notifications DROP CONSTRAINT IF EXISTS user_notifications_notification_type_check;
ALTER TABLE user_notifications ADD CONSTRAINT user_notifications_notification_type_check
    CHECK (notification_type IN (
        'complaint_update', 'comment', 'announcement', 'event_update', 'event_reminder',
        'society_post'
    ));

CREATE TABLE IF NOT EXISTS moderation_actions (
    id UUID PRIMARY KEY,
    admin_id UUID NOT NULL REFERENCES accounts(id) ON DELETE RESTRICT,
    target_account_id UUID REFERENCES accounts(id) ON DELETE CASCADE,
    post_id UUID REFERENCES posts(id) ON DELETE CASCADE,
    comment_id UUID REFERENCES post_comments(id) ON DELETE CASCADE,
    action TEXT NOT NULL,
    expires_at TIMESTAMPTZ,
    notes TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

ALTER TABLE moderation_actions DROP CONSTRAINT IF EXISTS moderation_actions_action_check;
ALTER TABLE moderation_actions ADD CONSTRAINT moderation_actions_action_check
    CHECK (action IN (
        'block_account', 'unblock_account', 'temporary_ban', 'clear_temporary_ban',
        'remove_post', 'dismiss_report', 'hide_comment', 'dismiss_comment_report'
    ));
ALTER TABLE moderation_actions ADD COLUMN IF NOT EXISTS comment_id UUID
    REFERENCES post_comments(id) ON DELETE CASCADE;

CREATE TABLE IF NOT EXISTS event_submissions (
    post_id UUID PRIMARY KEY REFERENCES posts(id) ON DELETE CASCADE,
    approval_status TEXT NOT NULL DEFAULT 'pending'
        CHECK (approval_status IN ('pending', 'approved', 'rejected')),
    reviewed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    reviewed_at TIMESTAMPTZ
);

CREATE TABLE IF NOT EXISTS event_details (
    post_id UUID PRIMARY KEY REFERENCES event_submissions(post_id) ON DELETE CASCADE,
    venue TEXT NOT NULL,
    starts_at TIMESTAMPTZ NOT NULL,
    ends_at TIMESTAMPTZ NOT NULL,
    category TEXT NOT NULL,
    event_status TEXT NOT NULL DEFAULT 'scheduled'
        CHECK (event_status IN ('scheduled', 'rescheduled', 'cancelled')),
    timezone_id TEXT NOT NULL DEFAULT 'Asia/Karachi',
    location_mode TEXT NOT NULL DEFAULT 'in_person'
        CHECK (location_mode IN ('in_person', 'online', 'hybrid')),
    registration_url TEXT,
    capacity INTEGER CHECK (capacity IS NULL OR capacity > 0),
    cost_label TEXT NOT NULL DEFAULT 'Free',
    accessibility_notes TEXT NOT NULL DEFAULT '',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    CHECK (ends_at > starts_at)
);

ALTER TABLE event_details ADD COLUMN IF NOT EXISTS timezone_id TEXT NOT NULL DEFAULT 'Asia/Karachi';
ALTER TABLE event_details ADD COLUMN IF NOT EXISTS location_mode TEXT NOT NULL DEFAULT 'in_person';
ALTER TABLE event_details ADD COLUMN IF NOT EXISTS registration_url TEXT;
ALTER TABLE event_details ADD COLUMN IF NOT EXISTS capacity INTEGER;
ALTER TABLE event_details ADD COLUMN IF NOT EXISTS cost_label TEXT NOT NULL DEFAULT 'Free';
ALTER TABLE event_details ADD COLUMN IF NOT EXISTS accessibility_notes TEXT NOT NULL DEFAULT '';
ALTER TABLE event_details DROP CONSTRAINT IF EXISTS event_details_location_mode_check;
ALTER TABLE event_details ADD CONSTRAINT event_details_location_mode_check
    CHECK (location_mode IN ('in_person', 'online', 'hybrid'));
ALTER TABLE event_details DROP CONSTRAINT IF EXISTS event_details_capacity_check;
ALTER TABLE event_details ADD CONSTRAINT event_details_capacity_check
    CHECK (capacity IS NULL OR capacity > 0);

CREATE INDEX IF NOT EXISTS ix_event_details_upcoming
    ON event_details (starts_at, post_id)
    WHERE event_status <> 'cancelled';

CREATE TABLE IF NOT EXISTS event_rsvps (
    post_id UUID NOT NULL REFERENCES event_details(post_id) ON DELETE CASCADE,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    response TEXT NOT NULL CHECK (response IN ('interested', 'going')),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (post_id, account_id)
);
CREATE INDEX IF NOT EXISTS ix_event_rsvps_account
    ON event_rsvps (account_id, updated_at DESC);

CREATE TABLE IF NOT EXISTS event_subscriptions (
    post_id UUID NOT NULL REFERENCES event_details(post_id) ON DELETE CASCADE,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    notify_changes BOOLEAN NOT NULL DEFAULT TRUE,
    reminders_enabled BOOLEAN NOT NULL DEFAULT TRUE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (post_id, account_id)
);
CREATE INDEX IF NOT EXISTS ix_event_subscriptions_account
    ON event_subscriptions (account_id, updated_at DESC);

CREATE TABLE IF NOT EXISTS event_reminder_deliveries (
    post_id UUID NOT NULL REFERENCES event_details(post_id) ON DELETE CASCADE,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    reminder_window TEXT NOT NULL CHECK (reminder_window = '24h'),
    sent_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (post_id, account_id, reminder_window)
);

CREATE TABLE IF NOT EXISTS event_revisions (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES event_details(post_id) ON DELETE CASCADE,
    version INTEGER NOT NULL,
    changed_by UUID REFERENCES accounts(id) ON DELETE SET NULL,
    change_summary TEXT NOT NULL,
    previous_values JSONB NOT NULL DEFAULT '{}'::jsonb,
    new_values JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (post_id, version)
);
CREATE INDEX IF NOT EXISTS ix_event_revisions_post_created
    ON event_revisions (post_id, created_at DESC);

CREATE TABLE IF NOT EXISTS monthly_complaint_reports (
    report_month DATE PRIMARY KEY,
    generated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    complaint_count INTEGER NOT NULL DEFAULT 0,
    similar_group_count INTEGER NOT NULL DEFAULT 0,
    summary JSONB NOT NULL DEFAULT '{}'::jsonb
);

CREATE TABLE IF NOT EXISTS authority_ratings (
    id UUID PRIMARY KEY,
    post_id UUID NOT NULL REFERENCES posts(id) ON DELETE CASCADE,
    student_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    authority_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    score SMALLINT NOT NULL CHECK (score BETWEEN 1 AND 5),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (post_id, student_id, authority_id)
);

ALTER TABLE posts ADD COLUMN IF NOT EXISTS likes_count INTEGER NOT NULL DEFAULT 0;
ALTER TABLE posts ADD COLUMN IF NOT EXISTS comments_count INTEGER NOT NULL DEFAULT 0;
ALTER TABLE posts ADD COLUMN IF NOT EXISTS severity_count INTEGER NOT NULL DEFAULT 0;

CREATE OR REPLACE FUNCTION update_post_interaction_count()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        IF NEW.interaction_type = 'like' THEN
            UPDATE posts SET likes_count = likes_count + 1 WHERE id = NEW.post_id;
        ELSIF NEW.interaction_type = 'severity' THEN
            UPDATE posts SET severity_count = severity_count + 1 WHERE id = NEW.post_id;
        END IF;
        RETURN NEW;
    ELSIF TG_OP = 'DELETE' THEN
        IF OLD.interaction_type = 'like' THEN
            UPDATE posts SET likes_count = GREATEST(likes_count - 1, 0) WHERE id = OLD.post_id;
        ELSIF OLD.interaction_type = 'severity' THEN
            UPDATE posts SET severity_count = GREATEST(severity_count - 1, 0) WHERE id = OLD.post_id;
        END IF;
        RETURN OLD;
    END IF;
END;
$$;

DROP TRIGGER IF EXISTS trg_post_interaction_count ON post_interactions;
CREATE TRIGGER trg_post_interaction_count
AFTER INSERT OR DELETE ON post_interactions
FOR EACH ROW EXECUTE FUNCTION update_post_interaction_count();

CREATE OR REPLACE FUNCTION update_post_comment_count()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        UPDATE posts SET comments_count = comments_count + 1 WHERE id = NEW.post_id;
        RETURN NEW;
    ELSIF TG_OP = 'DELETE' THEN
        UPDATE posts SET comments_count = GREATEST(comments_count - 1, 0) WHERE id = OLD.post_id;
        RETURN OLD;
    END IF;
END;
$$;

DROP TRIGGER IF EXISTS trg_post_comment_count ON post_comments;
CREATE TRIGGER trg_post_comment_count
AFTER INSERT OR DELETE ON post_comments
FOR EACH ROW EXECUTE FUNCTION update_post_comment_count();

UPDATE posts p SET
    likes_count = (SELECT count(*) FROM post_interactions i WHERE i.post_id = p.id AND i.interaction_type = 'like'),
    comments_count = (SELECT count(*) FROM post_comments c WHERE c.post_id = p.id),
    severity_count = (SELECT count(*) FROM post_interactions i WHERE i.post_id = p.id AND i.interaction_type = 'severity');

ALTER TABLE posts ADD COLUMN IF NOT EXISTS search_vector tsvector
    GENERATED ALWAYS AS (to_tsvector('english', coalesce(title, '') || ' ' || coalesce(body, ''))) STORED;
CREATE INDEX IF NOT EXISTS ix_posts_search ON posts USING GIN(search_vector);

CREATE UNIQUE INDEX IF NOT EXISTS ux_complaint_routes_category_lower
    ON complaint_routes (lower(category));
CREATE INDEX IF NOT EXISTS ix_authority_assignments_authority
    ON authority_assignments (authority_id);
CREATE INDEX IF NOT EXISTS ix_complaint_routes_active
    ON complaint_routes (is_active, lower(category));

CREATE OR REPLACE FUNCTION campussync_authority_grant_matches(
    viewer_id UUID,
    required_permission TEXT,
    post_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    WITH RECURSIVE branch(account_id) AS (
        SELECT viewer_id
        UNION
        SELECT membership.team_account_id
          FROM authority_team_memberships membership
         WHERE membership.member_account_id = viewer_id
        UNION
        SELECT child.account_id
          FROM authority_accounts child
          JOIN branch parent ON child.parent_account_id = parent.account_id
    ), effective_grants AS (
        SELECT g.account_id, g.permission_key, g.scope_type, g.scope_department
          FROM authority_permission_grants g
         WHERE g.account_id = viewer_id
        UNION ALL
        SELECT g.account_id, g.permission_key, g.scope_type, g.scope_department
          FROM authority_permission_grants g
          JOIN authority_team_memberships membership
            ON membership.team_account_id = g.account_id
         WHERE membership.member_account_id = viewer_id
    )
    SELECT EXISTS (
        SELECT 1
          FROM effective_grants g
          JOIN posts p ON p.id = post_id
         WHERE g.permission_key = required_permission
           AND (
               g.scope_type = 'global'
               OR (g.scope_type = 'assigned' AND EXISTS (
                   SELECT 1 FROM authority_assignments aa
                    WHERE aa.post_id = p.id
                      AND (aa.authority_id = viewer_id OR EXISTS (
                          SELECT 1 FROM authority_team_memberships membership
                           WHERE membership.team_account_id = aa.authority_id
                             AND membership.member_account_id = viewer_id
                      ))
               ))
               OR (g.scope_type = 'department'
                   AND lower(g.scope_department) = lower(p.department_name))
               OR (g.scope_type = 'branch' AND EXISTS (
                   SELECT 1
                     FROM authority_assignments aa
                     JOIN branch b ON b.account_id = aa.authority_id
                    WHERE aa.post_id = p.id
               ))
           )
    );
$$;

CREATE OR REPLACE FUNCTION campussync_authority_can_reassign_to(
    viewer_id UUID,
    target_authority_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    WITH RECURSIVE branch(account_id) AS (
        SELECT viewer_id
        UNION
        SELECT membership.team_account_id
          FROM authority_team_memberships membership
         WHERE membership.member_account_id = viewer_id
        UNION
        SELECT child.account_id
          FROM authority_accounts child
          JOIN branch parent ON child.parent_account_id = parent.account_id
    ), effective_grants AS (
        SELECT g.account_id, g.scope_type, g.scope_department
          FROM authority_permission_grants g
         WHERE g.account_id = viewer_id AND g.permission_key = 'complaint.reassign_department'
        UNION ALL
        SELECT g.account_id, g.scope_type, g.scope_department
          FROM authority_permission_grants g
          JOIN authority_team_memberships membership ON membership.team_account_id = g.account_id
         WHERE membership.member_account_id = viewer_id
           AND g.permission_key = 'complaint.reassign_department'
    )
    SELECT EXISTS (
        SELECT 1
          FROM effective_grants grant_row
          JOIN authority_accounts target ON target.account_id = target_authority_id
          JOIN accounts target_account ON target_account.id = target.account_id
         WHERE target_account.role = 'authority'
           AND target_account.is_verified
           AND NOT target_account.is_blocked
           AND (target_account.banned_until IS NULL OR target_account.banned_until <= NOW())
           AND (
               (grant_row.scope_type = 'department'
                AND lower(grant_row.scope_department) = lower(target.department_name))
               OR (grant_row.scope_type = 'branch' AND EXISTS (
                   SELECT 1 FROM branch WHERE branch.account_id = target.account_id
               ))
           )
    );
$$;

CREATE OR REPLACE FUNCTION campussync_can_view_post(
    viewer_id UUID,
    viewer_role TEXT,
    post_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT EXISTS (
        SELECT 1
          FROM posts p
         WHERE p.id = post_id
           AND (
               viewer_role = 'admin'
               OR (
                   NOT p.is_removed
                   AND NOT p.is_deleted_by_author
                   AND (
                       p.is_official
                       OR p.author_id = viewer_id
                       OR (p.visibility = 'public' AND NOT p.is_sensitive
                           AND p.status <> 'pending_approval'
                           AND (p.post_type <> 'event' OR EXISTS (
                               SELECT 1 FROM event_submissions es
                                WHERE es.post_id = p.id AND es.approval_status = 'approved'
                           )))
                       OR (
                           viewer_role = 'authority'
                           AND p.post_type = 'complaint'
                           AND (
                               campussync_authority_grant_matches(
                                   viewer_id, 'complaint.view_assigned', p.id
                               )
                               OR campussync_authority_grant_matches(
                                   viewer_id, 'complaint.view_department', p.id
                               )
                               OR campussync_authority_grant_matches(
                                   viewer_id, 'complaint.view_branch', p.id
                               )
                           )
                       )
                   )
                   AND (
                       NOT p.is_sensitive
                       OR p.author_id = viewer_id
                       OR (
                           viewer_role = 'authority'
                           AND (
                               campussync_authority_grant_matches(
                                   viewer_id, 'complaint.view_sensitive', p.id
                               )
                           )
                       )
                   )
               )
           )
    );
$$;

CREATE OR REPLACE FUNCTION campussync_can_view_group_shared_material(
    viewer_id UUID,
    viewer_role TEXT,
    post_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT EXISTS (
        SELECT 1
          FROM posts target
         WHERE target.id = post_id
           AND target.merged_group_id IS NOT NULL
           AND EXISTS (
               SELECT 1 FROM complaint_group_members gm
                WHERE gm.group_id = target.merged_group_id
                  AND gm.post_id = target.id
           )
           AND NOT EXISTS (
               SELECT 1 FROM complaint_group_members gm
                WHERE gm.group_id = target.merged_group_id
                  AND NOT campussync_can_view_post(viewer_id, viewer_role, gm.post_id)
           )
    );
$$;

CREATE OR REPLACE FUNCTION campussync_can_share_group_resolution(requested_group_id UUID)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT COALESCE(
        count(*) > 1 AND bool_and(p.visibility = 'public' AND NOT p.is_sensitive),
        FALSE
    )
      FROM complaint_group_members gm
      JOIN posts p ON p.id = gm.post_id
     WHERE gm.group_id = requested_group_id;
$$;

DROP FUNCTION IF EXISTS campussync_can_view_post_media(UUID, TEXT, UUID);

CREATE OR REPLACE FUNCTION campussync_can_view_post_media(
    viewer_id UUID,
    viewer_role TEXT,
    post_id UUID,
    media_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT campussync_can_view_post(viewer_id, viewer_role, post_id)
       AND (
           NOT EXISTS (
               SELECT 1 FROM post_media pm
                WHERE pm.post_id = post_id
                  AND pm.media_id = media_id
                  AND pm.media_kind = 'resolution'
                  AND pm.is_group_shared
           )
           OR campussync_can_view_group_shared_material(
               viewer_id, viewer_role, post_id
           )
       );
$$;

CREATE OR REPLACE FUNCTION campussync_can_view_authority_queue(
    viewer_id UUID,
    viewer_role TEXT,
    queue_type TEXT,
    post_id UUID,
    assigned_authority_id UUID,
    is_escalated BOOLEAN
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT campussync_can_view_post(viewer_id, viewer_role, post_id)
       AND CASE
           WHEN viewer_role = 'admin' THEN
               queue_type <> 'escalated' OR is_escalated
           WHEN queue_type = 'assigned' THEN
               assigned_authority_id = viewer_id
               OR EXISTS (
                   SELECT 1 FROM authority_team_memberships membership
                    WHERE membership.team_account_id = assigned_authority_id
                      AND membership.member_account_id = viewer_id
               )
           WHEN queue_type = 'oversight' THEN
               assigned_authority_id IS DISTINCT FROM viewer_id
               AND (
                   campussync_authority_grant_matches(
                       viewer_id, 'complaint.view_department', post_id
                   )
                   OR campussync_authority_grant_matches(
                       viewer_id, 'complaint.view_branch', post_id
                   )
               )
           WHEN queue_type = 'escalated' THEN
               is_escalated
               AND (
                   assigned_authority_id = viewer_id
                   OR EXISTS (
                       SELECT 1 FROM authority_team_memberships membership
                        WHERE membership.team_account_id = assigned_authority_id
                          AND membership.member_account_id = viewer_id
                   )
                   OR campussync_authority_grant_matches(
                       viewer_id, 'complaint.view_department', post_id
                   )
                   OR campussync_authority_grant_matches(
                       viewer_id, 'complaint.view_branch', post_id
                   )
               )
           ELSE FALSE
       END;
$$;

CREATE OR REPLACE FUNCTION campussync_authority_can_receive_complaint(
    viewer_id UUID,
    post_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT EXISTS (
        SELECT 1
          FROM authority_accounts aa
          JOIN accounts a ON a.id = aa.account_id
          JOIN posts p ON p.id = post_id
         WHERE aa.account_id = viewer_id
           AND a.role = 'authority'
           AND a.is_verified
           AND NOT a.is_blocked
           AND NOT a.is_demo
           AND (a.banned_until IS NULL OR a.banned_until <= NOW())
           AND p.post_type = 'complaint'
           AND EXISTS (
               SELECT 1 FROM authority_permission_grants g
                WHERE g.account_id = viewer_id
                  AND g.permission_key IN (
                      'complaint.view_assigned',
                      'complaint.view_department',
                      'complaint.view_branch'
                  )
                  AND (
                      g.scope_type IN ('assigned', 'branch', 'global')
                      OR (g.scope_type = 'department'
                          AND lower(g.scope_department) = lower(p.department_name))
                  )
           )
           AND (
               NOT p.is_sensitive
               OR EXISTS (
                   SELECT 1 FROM authority_permission_grants g
                    WHERE g.account_id = viewer_id
                      AND g.permission_key = 'complaint.view_sensitive'
                      AND (
                          g.scope_type IN ('assigned', 'branch', 'global')
                          OR (g.scope_type = 'department'
                              AND lower(g.scope_department) = lower(p.department_name))
                      )
               )
           )
    );
$$;

CREATE OR REPLACE FUNCTION campussync_next_escalation_authority(
    post_id UUID,
    current_authority_id UUID
)
RETURNS UUID
LANGUAGE SQL
STABLE
AS $$
    SELECT CASE
               WHEN route.backup_authority_id IS NOT NULL
                    AND route.backup_authority_id <> current_authority_id
                    AND campussync_authority_can_receive_complaint(
                        route.backup_authority_id, p.id
                    )
                   THEN route.backup_authority_id
               WHEN current_authority.parent_account_id IS NOT NULL
                    AND current_authority.parent_account_id <> current_authority_id
                    AND campussync_authority_can_receive_complaint(
                        current_authority.parent_account_id, p.id
                    )
                   THEN current_authority.parent_account_id
               ELSE admin_queue.account_id
           END
      FROM posts p
      JOIN authority_assignments current_assignment
        ON current_assignment.post_id = p.id
       AND current_assignment.authority_id = current_authority_id
      JOIN authority_accounts current_authority
        ON current_authority.account_id = current_authority_id
      LEFT JOIN complaint_routes route
        ON lower(route.category) = lower(p.category)
      LEFT JOIN LATERAL (
          SELECT a.id AS account_id
            FROM accounts a
           WHERE a.role = 'admin'
             AND a.is_verified
             AND NOT a.is_blocked
             AND NOT a.is_demo
             AND (a.banned_until IS NULL OR a.banned_until <= NOW())
           ORDER BY a.created_at, a.id
           LIMIT 1
      ) admin_queue ON TRUE
     WHERE p.id = post_id
       AND p.post_type = 'complaint'
       AND p.status IN ('posted', 'working');
$$;

CREATE OR REPLACE FUNCTION campussync_initial_complaint_authority(post_id UUID)
RETURNS UUID
LANGUAGE SQL
STABLE
AS $$
    SELECT CASE
               WHEN campussync_authority_can_receive_complaint(route.authority_id, p.id)
                   THEN route.authority_id
               WHEN route.backup_authority_id IS NOT NULL
                    AND campussync_authority_can_receive_complaint(
                        route.backup_authority_id, p.id
                    )
                   THEN route.backup_authority_id
               ELSE admin_queue.account_id
           END
      FROM posts p
      LEFT JOIN complaint_routes route
        ON lower(route.category) = lower(p.category)
       AND route.is_active
      LEFT JOIN LATERAL (
          SELECT a.id AS account_id
            FROM accounts a
           WHERE a.role = 'admin'
             AND a.is_verified
             AND NOT a.is_blocked
             AND NOT a.is_demo
             AND (a.banned_until IS NULL OR a.banned_until <= NOW())
           ORDER BY a.created_at, a.id
           LIMIT 1
      ) admin_queue ON TRUE
     WHERE p.id = post_id
       AND p.post_type = 'complaint';
$$;

CREATE OR REPLACE FUNCTION campussync_can_rate_complaint(
    student_id UUID,
    post_id UUID,
    rated_authority_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT EXISTS (
        SELECT 1
          FROM posts p
          JOIN accounts student ON student.id = student_id
          JOIN authority_accounts authority
            ON authority.account_id = rated_authority_id
          JOIN authority_assignments assignment
            ON assignment.post_id = p.id
           AND assignment.authority_id = rated_authority_id
         WHERE p.id = post_id
           AND p.post_type = 'complaint'
           AND p.author_id = student_id
           AND student.role = 'student'
           AND p.status = 'resolved'
    );
$$;

CREATE OR REPLACE FUNCTION campussync_can_update_complaint(
    viewer_id UUID,
    viewer_role TEXT,
    post_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT viewer_role = 'admin'
        OR (
            viewer_role = 'authority'
            AND EXISTS (
                SELECT 1 FROM posts p
                 WHERE p.id = post_id
                   AND p.post_type = 'complaint'
                   AND campussync_can_view_post(viewer_id, viewer_role, p.id)
                   AND EXISTS (
                       SELECT 1 FROM authority_assignments assignment
                        WHERE assignment.post_id = p.id
                          AND (
                              assignment.authority_id = viewer_id
                              OR EXISTS (
                                  SELECT 1 FROM authority_team_memberships membership
                                   WHERE membership.team_account_id = assignment.authority_id
                                     AND membership.member_account_id = viewer_id
                              )
                          )
                          AND (
                              assignment.authority_id = viewer_id
                              OR assignment.handler_account_id IS NULL
                              OR assignment.handler_account_id = viewer_id
                          )
                   )
                   AND campussync_authority_grant_matches(
                       viewer_id, 'complaint.update_assigned', p.id
                   )
                   AND (
                       NOT p.is_sensitive
                       OR campussync_authority_grant_matches(
                           viewer_id, 'complaint.view_sensitive', p.id
                       )
                   )
            )
        );
$$;

CREATE OR REPLACE FUNCTION campussync_can_merge_complaint(
    viewer_id UUID,
    viewer_role TEXT,
    post_id UUID
)
RETURNS BOOLEAN
LANGUAGE SQL
STABLE
AS $$
    SELECT viewer_role = 'admin'
        OR (
            viewer_role = 'authority'
            AND campussync_can_view_post(viewer_id, viewer_role, post_id)
            AND campussync_authority_grant_matches(
                viewer_id, 'complaint.merge_assigned', post_id
            )
            AND campussync_can_update_complaint(viewer_id, viewer_role, post_id)
        );
$$;

CREATE TABLE IF NOT EXISTS password_reset_codes (
    id UUID PRIMARY KEY,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    code_hash TEXT NOT NULL,
    expires_at TIMESTAMPTZ NOT NULL,
    consumed_at TIMESTAMPTZ,
    attempts INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS ix_password_reset_account_expiry
    ON password_reset_codes (account_id, expires_at DESC)
    WHERE consumed_at IS NULL;

UPDATE accounts
   SET avatar_url = replace(avatar_url, '/api/media/', '/api/v1/media/')
 WHERE avatar_url LIKE '/api/media/%';

CREATE TABLE IF NOT EXISTS departments (
    name TEXT PRIMARY KEY,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO departments (name) VALUES
    ('Computer Science'),
    ('Electrical Engineering'),
    ('Mechanical Engineering'),
    ('Civil Engineering'),
    ('Chemical Engineering'),
    ('Architecture'),
    ('Mathematics'),
    ('Physics'),
    ('University Administration')
ON CONFLICT (name) DO NOTHING;

CREATE TABLE IF NOT EXISTS complaint_categories (
    name TEXT PRIMARY KEY,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO complaint_categories (name) VALUES
    ('Academics'),
    ('Hostel'),
    ('Transport'),
    ('IT & WiFi'),
    ('Facilities'),
    ('Cafeteria'),
    ('Security'),
    ('Other')
ON CONFLICT (name) DO NOTHING;

-- Isolated training/demo examples. Only the explicit development seed script
-- populates this table; synthetic examples never enter posts or the live feed.
CREATE TABLE IF NOT EXISTS ml_training_examples (
    id UUID PRIMARY KEY,
    dataset_version TEXT NOT NULL,
    source_example_id TEXT NOT NULL,
    split TEXT NOT NULL CHECK (split IN ('train', 'val', 'test')),
    title TEXT NOT NULL,
    body TEXT NOT NULL,
    category TEXT NOT NULL CHECK (category IN (
        'Academics', 'Administration', 'Campus Facilities', 'Examinations',
        'Fees & Finance', 'Food & Dining', 'Health & Wellbeing',
        'Hostel & Accommodation', 'IT & Wi-Fi', 'Library', 'Other',
        'Safety & Security', 'Transport & Parking'
    )),
    provenance TEXT NOT NULL CHECK (provenance = 'synthetic'),
    is_synthetic BOOLEAN NOT NULL DEFAULT TRUE CHECK (is_synthetic),
    is_sensitive BOOLEAN NOT NULL DEFAULT FALSE CHECK (NOT is_sensitive),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (dataset_version, source_example_id)
);

CREATE INDEX IF NOT EXISTS ix_ml_training_examples_dataset_split_category
    ON ml_training_examples (dataset_version, split, category);

CREATE TABLE IF NOT EXISTS society_categories (
    name TEXT PRIMARY KEY,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO society_categories (name) VALUES
    ('Technical'),
    ('Cultural'),
    ('Sports'),
    ('Literary'),
    ('Social Welfare'),
    ('Academic'),
    ('Other')
ON CONFLICT (name) DO NOTHING;

ALTER TABLE accounts
    ADD COLUMN IF NOT EXISTS can_view_sensitive_cases BOOLEAN NOT NULL DEFAULT FALSE;

CREATE TABLE IF NOT EXISTS polls (
    id UUID PRIMARY KEY,
    question TEXT NOT NULL,
    created_by UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    expires_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS poll_options (
    id UUID PRIMARY KEY,
    poll_id UUID NOT NULL REFERENCES polls(id) ON DELETE CASCADE,
    label TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS poll_votes (
    poll_id UUID NOT NULL REFERENCES polls(id) ON DELETE CASCADE,
    option_id UUID NOT NULL REFERENCES poll_options(id) ON DELETE CASCADE,
    account_id UUID NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (poll_id, account_id)
);

-- Academic PMS v1 reference data corresponding to HasData in PmsDbContext.
-- EF migrations normally manage these rows; this is a readable reference.

INSERT INTO channels (id, code, name, is_enabled, created_at, updated_at)
VALUES
    (1, 'ota-a', 'OTA A', true, '2026-09-29T00:00:00Z', '2026-09-29T00:00:00Z'),
    (2, 'ota-b', 'OTA B', true, '2026-09-29T00:00:00Z', '2026-09-29T00:00:00Z'),
    (3, 'ota-replace-simulator', 'OTA Replace Simulator', true, '2026-09-29T00:00:00Z', '2026-09-29T00:00:00Z');

-- The identity sequence starts at 1000 in the EF mapping; explicit seed IDs
-- 1..3 do not change that configured start value.

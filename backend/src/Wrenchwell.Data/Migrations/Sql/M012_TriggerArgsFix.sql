-- M012 fix forward (additive; M001 is applied and frozen): TG_ARGV is NULL when a trigger has no arguments, and
-- FOREACH over NULL raises 22004. Both immutability functions now treat no arguments as an empty list.
CREATE OR REPLACE FUNCTION platform.tg_immutable_keys() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE c text;
BEGIN
  IF NEW.id IS DISTINCT FROM OLD.id OR NEW.org_id IS DISTINCT FROM OLD.org_id THEN
    RAISE EXCEPTION 'id and org_id are immutable on %.%', TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW003';
  END IF;
  FOREACH c IN ARRAY COALESCE(TG_ARGV, '{}'::text[]) LOOP
    IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % is immutable on %.%', c, TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW003';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION platform.tg_immutable() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE c text;
BEGIN
  FOREACH c IN ARRAY COALESCE(TG_ARGV, '{}'::text[]) LOOP
    IF to_jsonb(NEW) -> c IS DISTINCT FROM to_jsonb(OLD) -> c THEN
      RAISE EXCEPTION 'column % is immutable on %.%', c, TG_TABLE_SCHEMA, TG_TABLE_NAME USING ERRCODE = 'WW003';
    END IF;
  END LOOP;
  RETURN NEW;
END $$;

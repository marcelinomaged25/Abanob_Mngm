#!/usr/bin/env bash
# One-off copy of the kids data (children, attendance, calls, follow-ups, learning content, quiz) from the old
# database to the new KIDS_DATABASE_URL database. It never touches the chat or knowledge tables.
#
#   OLD_DATABASE_URL='postgresql://...'  NEW_DATABASE_URL='postgresql://...'  ./scripts/copy-kids-db.sh
#
# Run it from your own computer (needs psql and pg_dump), not from chat. Do not paste the URLs anywhere else.
# Order: 1) deploy the API with KIDS_DATABASE_URL set (it creates the empty tables), 2) run this once,
# 3) check the row counts it prints. It refuses to run if the new database already has children in it.
#
# If the children were already restored into the new database from a backup (people is not empty), it switches to
# "extras only" mode: it copies just the tables that are still empty (settings, library, mass times, videos,
# lessons, notifications, quiz) and leaves the restored children, attendance and follow-up tables alone.
# It still refuses when any of those extra tables already has rows. FORCE=1 overrides both checks.
set -euo pipefail
: "${OLD_DATABASE_URL:?set OLD_DATABASE_URL}"
: "${NEW_DATABASE_URL:?set NEW_DATABASE_URL}"
if [ "$OLD_DATABASE_URL" = "$NEW_DATABASE_URL" ]; then echo "Old and new database are the same. Stop." >&2; exit 1; fi

# Parents first, so a plain data-only dump replays in a valid foreign-key order.
TABLES=(groups people settings visit_records call_assignments call_records attendance_records choir_evaluations
  learning_items library_books bible_videos mass_schedules parent_notifications attendance_comments followup_notes
  followup_requests reading_quiz_questions reading_quiz_attempts reading_verse_checks)

existing=$(psql "$NEW_DATABASE_URL" -Atqc "select count(*) from people" 2>/dev/null || echo missing)
if [ "$existing" = "missing" ]; then echo "The new database has no kids tables yet. Deploy the API with KIDS_DATABASE_URL first." >&2; exit 1; fi
EXTRAS=(settings learning_items library_books bible_videos mass_schedules parent_notifications
  reading_quiz_questions reading_quiz_attempts reading_verse_checks)
if [ "$existing" != "0" ] && [ "${FORCE:-}" != "1" ]; then
  filled=""
  for t in "${EXTRAS[@]}"; do
    [ "$t" = "settings" ] && continue  # the app seeds a few settings rows at startup
    c=$(psql "$NEW_DATABASE_URL" -Atqc "select count(*) from $t" 2>/dev/null || echo missing)
    if [ "$c" = "missing" ]; then echo "The new database has no $t table yet. Deploy the API with KIDS_DATABASE_URL first." >&2; exit 1; fi
    [ "$c" != "0" ] && filled="$filled $t"
  done
  if [ -n "$filled" ]; then echo "The new database already has children and data in:$filled. Refusing to copy over it (set FORCE=1 only if you know what you are doing)." >&2; exit 1; fi
  echo "Children are already in the new database. Copying only the extra tables: ${EXTRAS[*]}"
  TABLES=("${EXTRAS[@]}")
fi

args=()
for t in "${TABLES[@]}"; do args+=(-t "public.$t"); done

echo "Copying ${#TABLES[@]} tables..."
# The app seeds a few rows (for example groups and settings) when it starts, so clear them first, inside the same transaction.
# Dump to a file first: if the old database cannot be read, nothing at all is changed in the new one.
tmp=$(mktemp)
trap 'rm -f "$tmp"' EXIT
pg_dump "$OLD_DATABASE_URL" --data-only --no-owner --no-privileges "${args[@]}" > "$tmp"
{
  echo "begin;"
  echo "truncate $(IFS=,; echo "${TABLES[*]}") restart identity cascade;"
  cat "$tmp"
  echo "set search_path to public;"  # pg_dump empties the search path
  # bigserial counters continue after the copied ids
  for t in people learning_items library_books bible_videos mass_schedules parent_notifications followup_notes followup_requests reading_quiz_questions; do
    if printf '%s\n' "${TABLES[@]}" | grep -qx "$t"; then
      echo "select setval(pg_get_serial_sequence('$t','id'), greatest((select coalesce(max(id),0) from $t),1), (select count(*)>0 from $t));"
    fi
  done
  echo "commit;"
} | psql "$NEW_DATABASE_URL" -v ON_ERROR_STOP=1 -q -o /dev/null

echo "Row counts (old -> new):"
for t in "${TABLES[@]}"; do
  o=$(psql "$OLD_DATABASE_URL" -Atqc "select count(*) from $t")
  n=$(psql "$NEW_DATABASE_URL" -Atqc "select count(*) from $t")
  mark=OK; [ "$o" = "$n" ] || mark=MISMATCH
  printf '%-26s %8s -> %-8s %s\n' "$t" "$o" "$n" "$mark"
done

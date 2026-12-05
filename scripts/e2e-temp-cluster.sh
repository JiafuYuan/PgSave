#!/usr/bin/env bash
# 端到端自测：起一个临时 PostgreSQL 集群（不碰现有实例），跑 备份 → 校验 → 还原 → 比对。
# 用法: ./scripts/e2e-temp-cluster.sh [pg_bin_dir] [port]
set -euo pipefail

PGBIN="${1:-/usr/lib/postgresql/17/bin}"
PORT="${2:-55432}"
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DATA="$(mktemp -d)/pgdata"
BACKUPS="$(mktemp -d)/backups"
CLI="$ROOT/src/PgSave.Cli/bin/Debug/net10.0/pgsave"

cleanup() {
  "$PGBIN/pg_ctl" -D "$DATA" -m immediate stop >/dev/null 2>&1 || true
}
trap cleanup EXIT

"$PGBIN/initdb" -D "$DATA" -U postgres --auth=trust --encoding=UTF8 --locale=C >/dev/null
"$PGBIN/pg_ctl" -D "$DATA" -o "-p $PORT -c listen_addresses=127.0.0.1" -l "$DATA/pg.log" -w start >/dev/null
PSQL=("$PGBIN/psql" -h 127.0.0.1 -p "$PORT" -U postgres)

"$PGBIN/createdb" -h 127.0.0.1 -p "$PORT" -U postgres shop
"${PSQL[@]}" -d shop -v ON_ERROR_STOP=1 -q <<'SQL'
CREATE TABLE customers (id bigserial PRIMARY KEY, name text, email text UNIQUE);
CREATE TABLE orders (id bigserial PRIMARY KEY, customer_id bigint REFERENCES customers(id),
                     amount numeric(12,2), note text);
INSERT INTO customers(name, email) SELECT 'c'||g, 'u'||g||'@e.com' FROM generate_series(1, 200) g;
INSERT INTO orders(customer_id, amount, note)
SELECT 1 + (g % 200), (g % 99) + 0.5, CASE WHEN g % 100 = 0 THEN '中文备注 🚀' END
FROM generate_series(1, 5000) g;
SQL

echo "== 备份 =="
"$CLI" backup --out "$BACKUPS" --db shop --host 127.0.0.1 --port "$PORT" --user postgres --pg-bin "$PGBIN"

echo "== 校验 =="
"$CLI" verify --out "$BACKUPS" --all

echo "== 还原到新库 =="
"$CLI" restore --out "$BACKUPS" --db shop --target-db shop_restored \
  --host 127.0.0.1 --port "$PORT" --user postgres --pg-bin "$PGBIN"

echo "== 数据比对 =="
SRC=$("${PSQL[@]}" -d shop -t -A -c "select md5(string_agg(id::text||amount::text, ',' order by id)) from orders;")
DST=$("${PSQL[@]}" -d shop_restored -t -A -c "select md5(string_agg(id::text||amount::text, ',' order by id)) from orders;")
echo "源 $SRC"
echo "目标 $DST"
[ "$SRC" = "$DST" ] && echo "PASS：数据一致" || { echo "FAIL：数据不一致"; exit 1; }

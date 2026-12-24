#!/usr/bin/env python3
"""Web page for the Excel data migration: connect, upload, test run, import, see the status.

    python migration_ui.py            then open http://127.0.0.1:8765
    python migration_ui.py --port 9000

Runs on your own computer only. The database password is never written to disk. Uploaded files,
the generated SQL, the PIN lists and optional pre-import backups are kept in
<your home folder>/meettomanage-migration.

Needs:  pip install flask openpyxl bcrypt "psycopg[binary]"
Optional: pg_dump on the PATH (PostgreSQL client tools) for the "back up first" option.
"""
import argparse
import datetime as dt
import json
import os
import shutil
import subprocess
import sys
import threading
import time
import uuid
from pathlib import Path

import psycopg
from flask import Flask, abort, jsonify, request, send_file
from werkzeug.exceptions import HTTPException

import run_sql

PORT = 8765
HERE = Path(__file__).resolve().parent
WORK = Path.home() / "meettomanage-migration"
RUN_LOCK = threading.Lock()  # one test/import at a time

app = Flask(__name__)
app.config["MAX_CONTENT_LENGTH"] = 20 * 1024 * 1024


@app.before_request
def local_only():
    # Blocks other web sites open in the same browser from driving this page.
    if request.host not in (f"127.0.0.1:{PORT}", f"localhost:{PORT}"):
        abort(403)
    if request.method == "POST" and request.headers.get("X-Migration-UI") != "1":
        abort(403)


def connection_settings(data):
    return dict(host=data.get("host") or "localhost", port=data.get("port") or "5432",
                user=data.get("user") or "postgres", password=data.get("password") or "", connect_timeout=15)


def job_folder(job):
    try:
        folder = WORK / uuid.UUID(job).hex
    except (ValueError, TypeError, AttributeError):
        abort(404)
    if not folder.is_dir():
        abort(404)
    return folder


def read_status(folder):
    return json.loads((folder / "status.json").read_text(encoding="utf-8"))


def write_status(folder, event=None, **changes):
    """Updates status.json; `event` appends a line to the job's activity trail."""
    path = folder / "status.json"
    status = read_status(folder) if path.exists() else {}
    now = dt.datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    if event:
        status.setdefault("events", []).append(dict(t=now, text=event))
    status.update(changes, updated=now)
    path.write_text(json.dumps(status, indent=1), encoding="utf-8")
    return status


def folder_size(folder):
    return sum(p.stat().st_size for p in folder.rglob("*") if p.is_file())


def execute(folder, data, commit):
    """Runs the job's SQL on the chosen academy and returns the row counts before and after."""
    script = run_sql.load(folder / "data.sql")
    try:
        timeout = max(0, min(int(data.get("timeout") or 0), 3600))
    except (TypeError, ValueError):
        timeout = 0
    with psycopg.connect(dbname=data["database"], **connection_settings(data)) as connection:
        with connection.cursor() as cursor:
            if timeout:
                cursor.execute(f"SET LOCAL statement_timeout = {timeout * 1000}")
            before = run_sql.counts(cursor)
            cursor.execute(script)
            after = run_sql.counts(cursor)
        connection.commit() if commit else connection.rollback()
    return [dict(table=t, before=before[t], after=after[t], added=after[t] - before[t]) for t in run_sql.TABLES]


def backup_database(folder, data):
    """pg_dump of the academy database into the job folder; returns (file name, size in bytes)."""
    exe = shutil.which("pg_dump")
    if not exe:
        raise RuntimeError("pg_dump was not found on this computer. Install the PostgreSQL client tools, "
                           "or untick 'Back up the academy first' and take a backup another way.")
    settings = connection_settings(data)
    name = f"backup-{dt.datetime.now():%Y%m%d-%H%M%S}.dump"
    target = folder / name
    result = subprocess.run(
        [exe, f"--host={settings['host']}", f"--port={settings['port']}", f"--username={settings['user']}",
         "-Fc", f"--file={target}", f"--dbname={data['database']}"],
        capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=3600,
        env={**os.environ, "PGPASSWORD": settings["password"]})
    if result.returncode != 0:
        target.unlink(missing_ok=True)
        raise RuntimeError("Backup failed, nothing was imported: " + (result.stderr.strip() or "pg_dump error"))
    return name, target.stat().st_size


@app.errorhandler(psycopg.Error)
def database_error(error):
    return jsonify(error=str(error).split("\nCONTEXT:")[0]), 400


@app.errorhandler(413)
def too_large(error):
    return jsonify(error="The file is larger than 20 MB."), 413


@app.errorhandler(Exception)
def unexpected(error):
    if isinstance(error, HTTPException):
        return error
    return jsonify(error=f"{type(error).__name__}: {error}"), 500


@app.post("/api/connect")
def connect():
    data = request.get_json()
    with psycopg.connect(dbname=data.get("master") or "meettomanage_master", **connection_settings(data)) as connection:
        version = connection.execute("SHOW server_version").fetchone()[0]
        rows = connection.execute('SELECT "Code", "Name", "DatabaseName" FROM tenants ORDER BY "Code"').fetchall()
    return jsonify(version=version, pg_dump=bool(shutil.which("pg_dump")),
                   academies=[dict(code=c, name=n, database=d) for c, n, d in rows])


@app.post("/api/snapshot")
def snapshot():
    """Current row counts of the chosen academy, shown before anything is uploaded."""
    data = request.get_json()
    with psycopg.connect(dbname=data["database"], **connection_settings(data)) as connection:
        with connection.cursor() as cursor:
            counts = run_sql.counts(cursor)
    return jsonify(counts=[dict(table=t, count=counts[t]) for t in run_sql.TABLES])


@app.post("/api/upload")
def upload():
    excel = request.files.get("excel")
    if not excel or not excel.filename.lower().endswith(".xlsx"):
        return jsonify(error="Choose an .xlsx file."), 400
    job = uuid.uuid4().hex
    folder = WORK / job
    folder.mkdir(parents=True)
    excel.save(folder / "data.xlsx")
    note = (request.form.get("note") or "").strip()[:200]
    result = subprocess.run([sys.executable, str(HERE / "excel_to_sql.py"), str(folder / "data.xlsx")],
                            capture_output=True, text=True, encoding="utf-8", errors="replace",
                            env={**os.environ, "PYTHONIOENCODING": "utf-8"}, timeout=600)
    ok = result.returncode == 0
    log = (result.stdout + result.stderr).strip().replace(str(folder) + os.sep, "")
    write_status(folder, event="Excel file uploaded and converted" if ok else "Excel file uploaded, errors found",
                 job=job, file=excel.filename, note=note, state="Converted" if ok else "Excel has errors", log=log)
    return jsonify(job=job, ok=ok, log=log)


@app.post("/api/run")
def run():
    if not RUN_LOCK.acquire(blocking=False):
        return jsonify(error="Another test or import is still running. Wait for it to finish."), 409
    try:
        return run_job(request.get_json())
    finally:
        RUN_LOCK.release()


def run_job(data):
    folder = job_folder(data.get("job"))
    commit = bool(data.get("commit"))
    status = read_status(folder)
    if not (folder / "data.sql").exists():
        return jsonify(error="Fix the Excel errors and upload again."), 400
    if commit and (status.get("state") != "Test passed" or status.get("database") != data.get("database")
                   or status.get("host") != data.get("host")):
        return jsonify(error="Do a successful test run on this academy first."), 400
    where = dict(database=data.get("database"), host=data.get("host"), academy=data.get("academy"))
    label = data.get("academy") or data.get("database")
    started = time.time()
    backup = None
    try:
        if commit and data.get("backup"):
            backup = backup_database(folder, data)
            write_status(folder, event=f"Backup of {label} saved ({backup[0]})")
        counts = execute(folder, data, commit)
    except psycopg.Error as error:
        message = str(error).split("\nCONTEXT:")[0]
        write_status(folder, event=("Import failed: " if commit else "Test failed: ") + message,
                     state="Import failed" if commit else "Test failed", error=message, **where)
        return jsonify(error=message), 400
    except RuntimeError as error:
        write_status(folder, event=str(error), error=str(error), **where)
        return jsonify(error=str(error)), 400
    seconds = round(time.time() - started, 1)
    added = sum(c["added"] for c in counts)
    write_status(folder, event=(f"Imported into {label}: {added} records added" if commit
                                else f"Test run on {label} passed: {added} records would be added"),
                 state="Imported" if commit else "Test passed", counts=counts, error=None, seconds=seconds,
                 backup=backup[0] if backup else status.get("backup"), **where)
    return jsonify(counts=counts, seconds=seconds, backup=dict(name=backup[0], size=backup[1]) if backup else None)


@app.get("/api/history")
def history():
    jobs, total = [], 0
    for path in WORK.glob("*/status.json"):
        try:
            job = read_status(path.parent)
        except (OSError, ValueError):
            continue
        job["has_sql"] = (path.parent / "data.sql").exists()
        job["has_pins"] = any(path.parent.glob("data-pins-*.csv"))
        job["has_backup"] = any(path.parent.glob("backup-*.dump"))
        job["size"] = folder_size(path.parent)
        total += job["size"]
        job.pop("log", None)
        jobs.append(job)
    jobs.sort(key=lambda j: j.get("updated", ""), reverse=True)
    return jsonify(jobs=jobs[:200], storage=total)


@app.get("/api/job/<job>")
def job_details(job):
    folder = job_folder(job)
    status = read_status(folder)
    return jsonify(file=status.get("file"), state=status.get("state"), log=status.get("log", ""), counts=status.get("counts"),
                   note=status.get("note", ""), has_sql=(folder / "data.sql").exists())


@app.get("/api/job/<job>/sql")
def sql_preview(job):
    """The first lines of the generated SQL, so you can see what will run."""
    path = job_folder(job) / "data.sql"
    if not path.exists():
        abort(404)
    lines, size = [], path.stat().st_size
    with path.open(encoding="utf-8-sig", errors="replace") as handle:
        for number, line in enumerate(handle):
            if number >= 150:
                break
            lines.append(line.rstrip("\n")[:300])
    return jsonify(lines=lines, truncated=len(lines) >= 150, size=size)


@app.post("/api/delete")
def delete_job():
    folder = job_folder((request.get_json() or {}).get("job"))
    shutil.rmtree(folder, ignore_errors=True)
    return jsonify(ok=True)


@app.post("/api/cleanup")
def cleanup():
    """Deletes jobs not updated for N days. Imported jobs (they hold the backups) stay unless asked for."""
    data = request.get_json() or {}
    days = max(1, int(data.get("days") or 30))
    cutoff = dt.datetime.now() - dt.timedelta(days=days)
    removed = freed = 0
    for path in WORK.glob("*/status.json"):
        try:
            status = read_status(path.parent)
            updated = dt.datetime.strptime(status["updated"], "%Y-%m-%d %H:%M:%S")
        except (OSError, ValueError, KeyError):
            continue
        if updated < cutoff and (data.get("include_imported") or status.get("state") != "Imported"):
            freed += folder_size(path.parent)
            shutil.rmtree(path.parent, ignore_errors=True)
            removed += 1
    return jsonify(removed=removed, freed=freed)


@app.get("/api/download/<job>/<kind>")
def download(job, kind):
    folder = job_folder(job)
    pattern = {"pins": "data-pins-*.csv", "sql": "data.sql", "backup": "backup-*.dump", "excel": "data.xlsx"}.get(kind)
    files = sorted(folder.glob(pattern)) if pattern else []
    if not files:
        abort(404)
    return send_file(files[-1], as_attachment=True)


@app.get("/")
def page():
    return PAGE


PAGE = r"""<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Data Migration Console - Meet to Manage</title>
<style>
 :root{--navy:#081a33;--navy2:#0f2a52;--accent:#2f5bea;--accent-d:#2447c4;--accent-soft:#e8eeff;--bg:#f1f4f9;--card:#fff;--line:#e3e8f1;--txt:#101c33;--mut:#66748f;
  --ok:#0b9b6a;--ok-bg:#e0f5ec;--err:#d12a3c;--err-bg:#fde7ea;--warn:#a96b0b;--warn-bg:#fcf0d6;--head:#f7f9fc;--field:#fff;--fieldline:#cdd5e4;--logbg:#0a1322;
  --shadow:0 1px 2px rgba(8,26,51,.04),0 8px 24px rgba(8,26,51,.06)}
 [data-theme=dark]{--bg:#0b1322;--card:#131d33;--line:#22304d;--txt:#e6ecf8;--mut:#8b9bbb;--accent-soft:#1a2a55;--ok-bg:#0e3a2c;--err-bg:#431a24;--warn-bg:#44350f;--head:#0f182c;--field:#0d1628;--fieldline:#2b3c5f;--shadow:0 1px 2px rgba(0,0,0,.3),0 8px 24px rgba(0,0,0,.25)}
 *{box-sizing:border-box}
 body{font:14px/1.55 Inter,"Segoe UI",system-ui,-apple-system,sans-serif;margin:0;background:var(--bg);color:var(--txt);-webkit-font-smoothing:antialiased}
 [hidden]{display:none!important}
 .shell{display:grid;grid-template-columns:252px 1fr;min-height:100vh}
 /* sidebar */
 .side{background:linear-gradient(180deg,var(--navy),#06122a);color:#c9d6ef;display:flex;flex-direction:column;position:sticky;top:0;height:100vh;padding:22px 14px}
 .brand{display:flex;align-items:center;gap:12px;padding:0 8px 22px;border-bottom:1px solid rgba(255,255,255,.08)}
 .logo{width:38px;height:38px;border-radius:10px;background:linear-gradient(135deg,#5b8cff,#2f5bea);display:grid;place-items:center;box-shadow:0 4px 14px rgba(47,91,234,.45)}
 .brand b{display:block;color:#fff;font-size:15px;line-height:1.2;letter-spacing:.2px}.brand small{color:#8aa0c8;font-size:11.5px}
 .nav{margin:18px 0;display:grid;gap:4px}
 .nav button{display:flex;align-items:center;gap:12px;width:100%;background:none;border:0;color:#b4c4e2;padding:10px 12px;border-radius:10px;font:inherit;font-weight:550;cursor:pointer;text-align:left;margin:0}
 .nav button:hover{background:rgba(255,255,255,.07);color:#fff}.nav button.on{background:rgba(91,140,255,.18);color:#fff;box-shadow:inset 3px 0 0 #5b8cff}
 .nav .cnt{margin-left:auto;font-size:11px;background:rgba(255,255,255,.12);border-radius:99px;padding:0 8px}
 .side .grow{flex:1}
 .conn{margin:0 4px 14px;padding:12px;border-radius:12px;background:rgba(255,255,255,.06);font-size:12.5px}
 .conn .dot{display:inline-block;width:8px;height:8px;border-radius:50%;background:#64748b;margin-right:8px}.conn .dot.on{background:#34d399;box-shadow:0 0 0 4px rgba(52,211,153,.2)}
 .conn small{display:block;color:#8aa0c8;margin-top:2px}
 .side .ghostbtn{background:rgba(255,255,255,.08);border:1px solid rgba(255,255,255,.14);color:#dbe6fb;margin:0 4px;width:calc(100% - 8px)}
 svg.i{width:18px;height:18px;fill:none;stroke:currentColor;stroke-width:1.9;stroke-linecap:round;stroke-linejoin:round;flex:none}
 /* content */
 .content{min-width:0;padding:0 36px 60px}
 .top{display:flex;justify-content:space-between;align-items:flex-end;gap:16px;padding:28px 0 18px;flex-wrap:wrap}
 .top h1{font-size:24px;margin:0;letter-spacing:-.4px}.top p{margin:3px 0 0;color:var(--mut)}
 .crumb{font-size:12px;text-transform:uppercase;letter-spacing:1px;color:var(--accent);font-weight:700}
 .wizard{display:flex;margin-bottom:22px;background:var(--card);border:1px solid var(--line);border-radius:14px;box-shadow:var(--shadow);overflow:hidden}
 .wizard div{flex:1;padding:13px 16px;display:flex;align-items:center;gap:11px;color:var(--mut);font-weight:600;font-size:13px;position:relative;border-right:1px solid var(--line)}
 .wizard div:last-child{border:0}.wizard i{font-style:normal;width:26px;height:26px;border-radius:50%;display:grid;place-items:center;background:var(--line);font-size:12px;flex:none}
 .wizard small{display:block;font-weight:400;font-size:11.5px}
 .wizard .active{color:var(--txt);background:var(--accent-soft)}.wizard .active i{background:var(--accent);color:#fff}
 .wizard .done{color:var(--txt)}.wizard .done i{background:var(--ok);color:#fff}
 .layout{display:grid;grid-template-columns:minmax(0,1fr) 300px;gap:22px;align-items:start}
 .aside{position:sticky;top:18px;display:grid;gap:16px}
 .card{background:var(--card);border:1px solid var(--line);border-radius:14px;box-shadow:var(--shadow);margin-bottom:18px}
 .aside .card{margin:0}
 .card-h{padding:16px 22px;border-bottom:1px solid var(--line);display:flex;justify-content:space-between;align-items:center;gap:10px}
 .card-h h2{margin:0;font-size:15px;font-weight:650;display:flex;align-items:center;gap:10px}
 .num{width:24px;height:24px;border-radius:7px;background:var(--accent-soft);color:var(--accent);display:grid;place-items:center;font-size:12.5px;font-weight:700}
 .card-b{padding:18px 22px}
 .grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:14px}
 label{display:block;font-size:11.5px;font-weight:700;color:var(--mut);text-transform:uppercase;letter-spacing:.6px}
 input,select,textarea{width:100%;margin-top:6px;padding:9px 12px;border:1px solid var(--fieldline);border-radius:9px;font:inherit;background:var(--field);color:var(--txt);text-transform:none;letter-spacing:0;font-weight:400}
 input:focus,select:focus{outline:0;border-color:var(--accent);box-shadow:0 0 0 3px rgba(47,91,234,.18)}
 input[type=checkbox]{width:auto;margin:0 9px 0 0;accent-color:var(--accent)}
 .chk{display:flex;align-items:center;text-transform:none;letter-spacing:0;font-size:14px;font-weight:500;color:var(--txt);margin-top:14px;cursor:pointer}
 button{padding:9px 18px;border:0;border-radius:9px;background:var(--accent);color:#fff;font:inherit;font-weight:600;cursor:pointer;transition:.15s;display:inline-flex;align-items:center;gap:8px}
 button:hover{background:var(--accent-d)}button:disabled{opacity:.4;cursor:not-allowed}
 button.save{background:#14895a}button.save:hover{background:#0f6e47}
 button.ghost{background:var(--card);color:var(--txt);border:1px solid var(--line)}button.ghost:hover{background:var(--head)}
 button.danger{background:var(--err)}button.sm{padding:4px 11px;font-size:12.5px}
 .row{display:flex;gap:10px;flex-wrap:wrap;align-items:center;margin-top:16px}.row.t0{margin-top:0}
 table{width:100%;border-collapse:collapse;font-size:13.5px}
 th{font-size:11px;text-transform:uppercase;letter-spacing:.7px;color:var(--mut);background:var(--head);font-weight:700}
 th,td{border-bottom:1px solid var(--line);padding:9px 12px;text-align:left}td.n,th.n{text-align:right;font-variant-numeric:tabular-nums}
 tr.added td{font-weight:600}tr.total td{background:var(--head);font-weight:700}tbody tr:hover td{background:var(--head)}.plus{color:var(--ok)}
 .tablewrap{border:1px solid var(--line);border-radius:12px;overflow:auto;max-height:420px}
 .kpis{display:grid;grid-template-columns:repeat(3,1fr);gap:12px;margin-bottom:16px}
 .kpi{border:1px solid var(--line);border-radius:12px;padding:12px 16px;background:var(--head)}
 .kpi label{font-size:10.5px}.kpi .v{font-size:22px;font-weight:700;letter-spacing:-.3px}
 .log{background:var(--logbg);color:#c9d6ef;border-radius:12px;padding:12px 16px;max-height:280px;overflow:auto;font:12.5px/1.65 "JetBrains Mono",Consolas,monospace;white-space:pre-wrap;margin-top:10px}
 .log .w{color:#fbbf24}.log .e{color:#ff8a96}
 .msg{margin-top:12px;font-weight:600;white-space:pre-wrap}.bad{color:var(--err)}.good{color:var(--ok)}
 .mut{color:var(--mut)}.hint{font-size:12.5px;color:var(--mut);margin-top:6px}
 .chips{display:flex;gap:8px;flex-wrap:wrap;margin-top:12px}
 .chip{padding:3px 12px;border-radius:99px;font-size:12.5px;font-weight:600;background:var(--line);color:var(--mut)}
 .chip.ok{background:var(--ok-bg);color:var(--ok)}.chip.warn{background:var(--warn-bg);color:var(--warn)}.chip.err{background:var(--err-bg);color:var(--err)}.chip.info{background:var(--accent-soft);color:var(--accent)}
 .badge{display:inline-block;padding:2px 11px;border-radius:99px;font-size:12px;font-weight:650;background:var(--line);color:var(--mut);white-space:nowrap}
 .badge.Imported{background:var(--ok-bg);color:var(--ok)}.badge.Test.passed,.badge.Converted{background:var(--accent-soft);color:var(--accent)}.badge.fail{background:var(--err-bg);color:var(--err)}
 .drop{border:2px dashed var(--fieldline);border-radius:14px;padding:26px;text-align:center;color:var(--mut);cursor:pointer;transition:.15s;display:block;text-transform:none;letter-spacing:0;font-size:14px;font-weight:400}
 .drop:hover,.drop.over{border-color:var(--accent);background:var(--accent-soft);color:var(--txt)}.drop b{color:var(--txt)}.drop svg{width:30px;height:30px;color:var(--accent);margin-bottom:6px}
 a{color:var(--accent);text-decoration:none;font-weight:550}a:hover{text-decoration:underline}.dl a{margin-right:14px}
 .summary dl{margin:0;padding:6px 20px 14px}.summary dt{font-size:10.5px;text-transform:uppercase;letter-spacing:.8px;color:var(--mut);font-weight:700;margin-top:12px}
 .summary dd{margin:2px 0 0;font-weight:600;word-break:break-word}
 .timeline{margin:0;padding:0;list-style:none}.timeline li{position:relative;padding:0 0 12px 20px;font-size:13px}
 .timeline li::before{content:"";position:absolute;left:3px;top:6px;width:9px;height:9px;border-radius:50%;background:var(--accent)}
 .timeline li::after{content:"";position:absolute;left:7px;top:16px;bottom:-4px;width:1px;background:var(--line)}.timeline li:last-child::after{display:none}
 .timeline time{display:block;font-size:11.5px;color:var(--mut)}
 .cmd{font:12.5px Consolas,monospace;background:var(--head);border:1px solid var(--line);border-radius:9px;padding:9px 12px;word-break:break-all;margin-top:8px}
 .banner{border-radius:12px;padding:14px 18px;margin-top:14px;background:var(--ok-bg);color:var(--ok);font-weight:600}
 .warnbox{border-radius:12px;padding:10px 16px;margin-top:14px;background:var(--warn-bg);color:var(--warn);font-weight:550;font-size:13px}
 .toolbar{display:flex;gap:10px;flex-wrap:wrap;align-items:center;margin-bottom:14px}.toolbar input,.toolbar select{margin:0;width:auto;min-width:160px}
 .toasts{position:fixed;right:22px;bottom:22px;display:grid;gap:10px;z-index:50}
 .toast{background:var(--navy);color:#fff;padding:12px 18px;border-radius:12px;box-shadow:0 10px 28px rgba(0,0,0,.3);font-size:13px;max-width:400px;border-left:4px solid var(--accent)}.toast.ok{border-color:#34d399}.toast.err{border-color:#f87171}
 .modal-bg{position:fixed;inset:0;background:rgba(5,12,28,.6);backdrop-filter:blur(2px);display:grid;place-items:center;z-index:60;padding:16px}
 .modal{background:var(--card);border-radius:16px;padding:24px;max-width:500px;width:100%;box-shadow:0 24px 60px rgba(0,0,0,.45)}
 .modal h3{margin:0 0 8px;font-size:18px}.modal p{margin:0 0 12px;color:var(--mut)}.modal .row{justify-content:flex-end}
 .spin{display:inline-block;width:13px;height:13px;border:2px solid currentColor;border-right-color:transparent;border-radius:50%;animation:s .7s linear infinite}
 @keyframes s{to{transform:rotate(360deg)}}
 @media(max-width:1100px){.layout{grid-template-columns:1fr}.aside{position:static}}
 @media(max-width:860px){.shell{grid-template-columns:1fr}.side{position:static;height:auto}.content{padding:0 16px 40px}.wizard small{display:none}.kpis{grid-template-columns:1fr}}
 @media print{.side,.wizard,.aside,.toasts,button,.noprint{display:none!important}.shell{display:block}.card{box-shadow:none;break-inside:avoid}body{background:#fff}}
</style></head><body>
<div class="shell">
<aside class="side">
 <div class="brand"><div class="logo" id="logo"></div><div><b>Data Migration</b><small>Meet to Manage &middot; Console</small></div></div>
 <nav class="nav">
  <button class="on" data-view="new" id="navNew"></button>
  <button data-view="history" id="navHist"></button>
 </nav>
 <div class="grow"></div>
 <div class="conn"><span class="dot" id="connDot"></span><b id="connTxt">Not connected</b><small id="connSub">Choose a server in step 1</small></div>
 <button class="ghostbtn" id="theme">Dark mode</button>
</aside>

<div class="content">
<div class="top"><div><div class="crumb" id="crumb">Excel &rarr; academy database</div><h1 id="title">New migration</h1><p id="subtitle">Upload an Excel file, test it safely, then import it into an academy.</p></div>
 <div id="topChip"></div></div>

<!-- ========== NEW MIGRATION ========== -->
<div id="view-new">
<div class="wizard" id="steps">
 <div><i>1</i><span>Connect<small>Server and academy</small></span></div>
 <div><i>2</i><span>Upload<small>Excel file</small></span></div>
 <div><i>3</i><span>Test run<small>Nothing is saved</small></span></div>
 <div><i>4</i><span>Import<small>Save permanently</small></span></div>
</div>
<div class="layout"><div>

<section class="card"><div class="card-h"><h2><span class="num">1</span>Database connection</h2><span class="mut" id="serverInfo"></span></div><div class="card-b">
 <div class="toolbar" style="margin-bottom:14px"><select id="profile"><option value="">Saved connections...</option></select>
  <button class="ghost sm" id="profSave">Save current</button><button class="ghost sm" id="profDel" disabled>Remove</button></div>
 <div class="grid">
  <label>Host<input id="host" value="localhost"></label>
  <label>Port<input id="port" value="5432"></label>
  <label>User<input id="user" value="postgres"></label>
  <label>Password<input id="password" type="password" autocomplete="off"></label>
  <label>Master database<input id="master" value="meettomanage_master"></label>
 </div>
 <div class="row"><button id="connect">Connect</button><label class="chk" style="margin:0"><input type="checkbox" id="showpw">Show password</label></div>
 <label style="margin-top:18px">Academy<select id="academy" disabled></select></label>
 <div class="msg" id="connectMsg"></div>
 <div id="snapBox" hidden><div class="chips" id="snapChips"></div><div class="warnbox" id="snapWarn" hidden></div></div>
</div></section>

<section class="card"><div class="card-h"><h2><span class="num">2</span>Excel file</h2></div><div class="card-b">
 <label class="drop" id="drop"><div id="dropIcon"></div><div id="dropText"><b>Drop the .xlsx file here</b> or click to browse</div><input type="file" id="excel" accept=".xlsx" hidden></label>
 <div class="grid" style="margin-top:14px">
  <label>Reference / note (optional)<input id="note" maxlength="200" placeholder="e.g. Batch 2 students, ticket 1042"></label>
  <label>Statement timeout<select id="timeout"><option value="0">No limit</option><option value="60">60 seconds</option><option value="300">5 minutes</option><option value="900">15 minutes</option></select></label>
 </div>
 <div class="row"><button id="upload">Upload and test</button><button id="retest" class="ghost" hidden>Run test again</button></div>
 <div class="msg" id="uploadMsg"></div>
 <div id="logBox" hidden>
  <div class="chips" id="logChips"></div>
  <div class="row" style="margin-top:10px"><button class="ghost sm" id="logToggle">Show log</button><button class="ghost sm" id="logCopy">Copy log</button></div>
  <div class="log" id="log" hidden></div>
 </div>
</div></section>

<section class="card"><div class="card-h"><h2><span class="num">3</span>Test result</h2><div class="row t0 noprint">
  <button class="ghost sm" id="sqlBtn" disabled>Preview SQL</button><button class="ghost sm" id="csvBtn" disabled>Download CSV</button><button class="ghost sm" id="printBtn" disabled>Print report</button></div></div><div class="card-b">
 <div id="counts" class="mut">Upload a file to see exactly what would be added.</div>
 <div class="log" id="sqlBox" hidden></div>
 <div class="dl" id="downloads" style="margin-top:12px"></div>
</div></section>

<section class="card"><div class="card-h"><h2><span class="num">4</span>Import</h2></div><div class="card-b">
 <label class="chk" style="margin-top:0"><input type="checkbox" id="backup" checked>Back up the academy first (pg_dump, saved with this job)</label>
 <div class="hint" id="backupHint">A restore command is shown after the import, in case you need to roll back.</div>
 <div class="row"><button id="import" class="save" disabled>Import into academy</button></div>
 <div class="msg" id="runMsg"></div>
 <div id="done" hidden></div>
</div></section>

</div>
<div class="aside">
 <div class="card summary"><div class="card-h"><h2>Summary</h2><span id="sumState"></span></div><dl>
  <dt>Server</dt><dd id="sServer">-</dd><dt>Academy</dt><dd id="sAcademy">-</dd><dt>File</dt><dd id="sFile">-</dd><dt>Reference</dt><dd id="sNote">-</dd>
  <dt>Records to add</dt><dd id="sAdded">-</dd><dt>Backup</dt><dd id="sBackup">-</dd></dl></div>
 <div class="card"><div class="card-h"><h2>Activity</h2></div><div class="card-b"><ul class="timeline" id="activity"><li class="mut">Nothing yet.</li></ul></div></div>
</div></div>
</div>

<!-- ========== HISTORY ========== -->
<div id="view-history" hidden>
 <div class="card"><div class="card-b">
  <div class="toolbar"><input id="hSearch" placeholder="Search file, academy or reference..."><select id="hStatus"><option value="">All statuses</option><option>Imported</option><option>Test passed</option><option>Converted</option><option>Test failed</option><option>Import failed</option><option>Excel has errors</option></select>
   <span class="mut" id="hInfo"></span><span style="flex:1"></span>
   <button class="ghost sm" id="hCsv">Export CSV</button><button class="ghost sm" id="hClean">Clean up...</button><button class="ghost sm" id="hRefresh">Refresh</button></div>
  <div class="tablewrap" id="history"><div class="mut" style="padding:20px">No uploads yet.</div></div>
 </div></div>
</div>
</div></div>
<div class="toasts" id="toasts"></div>
<script>
const $ = id => document.getElementById(id);
const ICON = {
  logo:'<ellipse cx="12" cy="5" rx="8" ry="3"/><path d="M4 5v6c0 1.7 3.6 3 8 3s8-1.3 8-3V5M4 11v6c0 1.7 3.6 3 8 3s8-1.3 8-3v-6"/>',
  up:'<path d="M12 16V4M7 9l5-5 5 5M4 20h16"/>', hist:'<path d="M3 12a9 9 0 1 0 3-6.7L3 8M3 3v5h5M12 7v5l3 2"/>'
};
const icon = n => '<svg class="i" viewBox="0 0 24 24">' + ICON[n] + '</svg>';
$('logo').innerHTML = icon('logo').replace('class="i"', 'class="i" style="color:#fff;width:20px;height:20px"');
$('navNew').innerHTML = icon('up') + 'New migration';
$('navHist').innerHTML = icon('hist') + 'History <span class="cnt" id="hCnt">0</span>';
$('dropIcon').innerHTML = icon('up').replace('class="i"', 'class="i" style="width:30px;height:30px;color:var(--accent)"');

const FIELDS = ['host','port','user','master'];
FIELDS.forEach(f => { const v = localStorage.getItem('mig.'+f); if (v) $(f).value = v; });
let job = null, connected = false, tested = false, imported = false, busyNow = false, S = {};

const h = (tag, text, cls) => { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; if (cls) e.className = cls; return e; };
const say = (id, text, kind) => { $(id).textContent = text; $(id).className = 'msg ' + (kind || ''); };
const mb = b => b >= 1073741824 ? (b / 1073741824).toFixed(2) + ' GB' : b >= 1048576 ? (b / 1048576).toFixed(1) + ' MB' : Math.max(1, Math.round(b / 1024)) + ' KB';
const conn = () => ({ host:$('host').value.trim(), port:$('port').value.trim(), user:$('user').value.trim(), password:$('password').value, master:$('master').value.trim() });
const chosen = () => { const o = $('academy').selectedOptions[0]; return o && o.value ? { database:o.value, academy:o.textContent, code:o.dataset.code } : null; };
const toast = (msg, kind) => { const t = h('div', msg, 'toast ' + (kind || '')); $('toasts').appendChild(t); setTimeout(() => t.remove(), kind === 'err' ? 7000 : 3500); };
const copy = (text, what) => navigator.clipboard.writeText(text).then(() => toast(what || 'Copied', 'ok'));
function download(name, text, type) { const a = h('a'); a.href = URL.createObjectURL(new Blob([text], { type: type || 'text/plain' })); a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 1000); }

async function api(url, body) {
  const options = { headers:{ 'X-Migration-UI':'1' } };
  if (body) { options.method = 'POST';
    if (body instanceof FormData) options.body = body;
    else { options.body = JSON.stringify(body); options.headers['Content-Type'] = 'application/json'; } }
  const response = await fetch(url, options);
  const data = await response.json().catch(() => ({}));
  if (!response.ok) throw new Error(data.error || 'Request failed (' + response.status + ')');
  return data;
}
function table(head, rows, numeric) {
  const t = h('table'); const r0 = t.createTHead().insertRow(); head.forEach((x, i) => { const th = h('th', x); if (numeric && numeric.includes(i)) th.className = 'n'; r0.appendChild(th); });
  const body = t.createTBody();
  rows.forEach(r => { const tr = body.insertRow(); r.forEach((x, i) => { const td = h('td'); x instanceof Node ? td.appendChild(x) : td.textContent = x; if (numeric && numeric.includes(i)) td.className = 'n'; tr.appendChild(td); }); });
  return t;
}
function links(id, kinds) {
  const span = h('span');
  [['pins','PIN list'],['sql','SQL'],['excel','Excel'],['backup','Backup']].filter(([k]) => !kinds || kinds.includes(k)).forEach(([kind, label]) => {
    const a = h('a', label); a.href = '/api/download/' + id + '/' + kind; span.appendChild(a); });
  return span;
}
function confirmBox({ title, body, ok, danger, type, extra }) {
  return new Promise(resolve => {
    const bg = h('div', undefined, 'modal-bg'), m = h('div', undefined, 'modal'); bg.appendChild(m);
    m.append(h('h3', title), h('p', body)); if (extra) m.appendChild(extra);
    let input = null; if (type) { input = h('input'); input.placeholder = type; input.autocomplete = 'off'; m.appendChild(input); }
    const row = h('div', undefined, 'row'), no = h('button', 'Cancel', 'ghost'), yes = h('button', ok, danger ? 'danger' : ''); row.append(no, yes); m.appendChild(row);
    if (input) { yes.disabled = true; input.oninput = () => yes.disabled = input.value.trim().toLowerCase() !== type.toLowerCase(); }
    const done = v => { bg.remove(); resolve(v); }; no.onclick = () => done(false); yes.onclick = () => done(true);
    bg.onclick = e => { if (e.target === bg) done(false); }; document.body.appendChild(bg); (input || yes).focus();
  });
}

// ---------- theme / views ----------
const setTheme = t => { document.documentElement.dataset.theme = t; localStorage.setItem('mig.theme', t); $('theme').textContent = t === 'dark' ? 'Light mode' : 'Dark mode'; };
setTheme(localStorage.getItem('mig.theme') || (matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light'));
$('theme').onclick = () => setTheme(document.documentElement.dataset.theme === 'dark' ? 'light' : 'dark');
$('showpw').onchange = () => { $('password').type = $('showpw').checked ? 'text' : 'password'; };
function view(v) {
  $('view-new').hidden = v !== 'new'; $('view-history').hidden = v !== 'history';
  document.querySelectorAll('.nav button').forEach(b => b.classList.toggle('on', b.dataset.view === v));
  $('title').textContent = v === 'new' ? 'New migration' : 'Migration history';
  $('subtitle').textContent = v === 'new' ? 'Upload an Excel file, test it safely, then import it into an academy.' : 'Every upload, test and import with its files and activity trail.';
  if (v === 'history') loadHistory();
}
document.querySelectorAll('.nav button').forEach(b => b.onclick = () => view(b.dataset.view));

// ---------- wizard / summary ----------
function render() {
  const c = chosen();
  const state = [connected && c, job, tested || imported, imported];
  const kids = [...$('steps').children]; kids.forEach((s, i) => s.className = state[i] ? 'done' : '');
  const first = kids.find(s => !s.classList.contains('done')); if (first) first.className = 'active';
  $('connDot').className = 'dot' + (connected ? ' on' : ''); $('connTxt').textContent = connected ? 'Connected' : 'Not connected';
  $('connSub').textContent = connected ? $('user').value + '@' + $('host').value + ':' + $('port').value : 'Choose a server in step 1';
  $('sServer').textContent = connected ? $('host').value + ':' + $('port').value + (S.version ? ' (PostgreSQL ' + S.version + ')' : '') : '-';
  $('sAcademy').textContent = c ? c.academy : '-'; $('sFile').textContent = S.file || '-'; $('sNote').textContent = S.note || '-';
  $('sAdded').textContent = S.added != null ? '+' + S.added.toLocaleString() : '-';
  $('sBackup').textContent = S.backup ? S.backup + ' (' + mb(S.backupSize) + ')' : ($('backup').checked ? 'Will be taken before import' : 'Off');
  const label = imported ? ['Imported', 'ok'] : tested ? ['Test passed', 'info'] : job ? ['Converted', 'info'] : ['Not started', ''];
  $('sumState').replaceChildren(h('span', label[0], 'chip ' + label[1])); $('topChip').replaceChildren(h('span', label[0], 'chip ' + label[1]));
  $('import').disabled = busyNow || !tested || imported || !c;
  ['sqlBtn','csvBtn','printBtn'].forEach(b => $(b).disabled = !S.counts);
  $('sqlBtn').disabled = !job || !tested && !imported;
}
function busy(on) { busyNow = on; ['connect','upload','retest'].forEach(i => $(i).disabled = on); $('academy').disabled = on || !connected; render(); }
function reset(keepFile) {
  job = null; tested = false; imported = false; S = { version: S.version, pgdump: S.pgdump };
  $('retest').hidden = true; $('downloads').textContent = ''; $('done').hidden = true; $('sqlBox').hidden = true; $('logBox').hidden = true;
  $('counts').className = 'mut'; $('counts').textContent = 'Upload a file to see exactly what would be added.'; say('runMsg', ''); say('uploadMsg', '');
  $('activity').replaceChildren(h('li', 'Nothing yet.', 'mut')); render();
}
function activity(events) {
  $('activity').replaceChildren(...(events && events.length ? events : [{ t: '', text: 'Nothing yet.' }]).map(e => { const li = h('li', e.text); if (e.t) li.prepend(h('time', e.t)); return li; }));
}
async function refreshActivity() { if (!job) return; try { const { jobs } = await api('/api/history'); const j = jobs.find(x => x.job === job); if (j) activity(j.events); } catch (e) { /* ignore */ } }

// ---------- connection profiles ----------
const profiles = () => JSON.parse(localStorage.getItem('mig.profiles') || '{}');
function loadProfiles() { const p = profiles(); $('profile').replaceChildren(new Option('Saved connections...', ''), ...Object.keys(p).map(n => new Option(n, n))); $('profDel').disabled = true; }
$('profile').onchange = () => { const p = profiles()[$('profile').value]; $('profDel').disabled = !p; if (!p) return; FIELDS.forEach(f => { $(f).value = p[f]; }); $('password').value = ''; $('password').focus(); toast('Profile loaded - enter the password and press Connect'); };
$('profSave').onclick = () => { const name = prompt('Name for this connection (the password is never saved):', $('host').value); if (!name) return;
  const p = profiles(); p[name.trim()] = Object.fromEntries(FIELDS.map(f => [f, $(f).value.trim()])); localStorage.setItem('mig.profiles', JSON.stringify(p)); loadProfiles(); $('profile').value = name.trim(); $('profDel').disabled = false; toast('Connection saved', 'ok'); };
$('profDel').onclick = () => { const p = profiles(); delete p[$('profile').value]; localStorage.setItem('mig.profiles', JSON.stringify(p)); loadProfiles(); };

// ---------- log / counts ----------
function showLog(text) {
  const box = $('log'); box.textContent = ''; let w = 0, e = 0;
  text.split(String.fromCharCode(10)).forEach(line => { const d = h('div', line || ' '); if (/error|fail|invalid/i.test(line)) { d.className = 'e'; e++; } else if (/warn/i.test(line)) { d.className = 'w'; w++; } box.appendChild(d); });
  const chips = $('logChips'); chips.textContent = '';
  chips.append(h('span', e ? e + ' error line(s)' : 'No errors', 'chip ' + (e ? 'err' : 'ok')), h('span', w ? w + ' warning line(s)' : 'No warnings', 'chip ' + (w ? 'warn' : 'ok')));
  $('logBox').hidden = false; box.hidden = !(e || w); $('logToggle').textContent = box.hidden ? 'Show log' : 'Hide log';
}
$('logToggle').onclick = () => { $('log').hidden = !$('log').hidden; $('logToggle').textContent = $('log').hidden ? 'Show log' : 'Hide log'; };
$('logCopy').onclick = () => copy($('log').textContent, 'Log copied');

function showCounts(counts, seconds) {
  const total = counts.reduce((a, c) => a + c.added, 0), touched = counts.filter(c => c.added).length;
  S.counts = counts; S.added = total;
  const k = h('div', undefined, 'kpis');
  [['Records to add', '+' + total.toLocaleString()], ['Tables affected', touched + ' of ' + counts.length], ['Run time', (seconds ?? 0) + ' s']].forEach(([l, v]) => { const d = h('div', undefined, 'kpi'); d.append(h('label', l), h('div', v, 'v')); k.appendChild(d); });
  const t = table(['Records','Before','After','Added'], counts.map(c => [c.table.replace(/_/g, ' '), c.before.toLocaleString(), c.after.toLocaleString(), c.added ? '+' + c.added.toLocaleString() : '0']), [1,2,3]);
  [...t.tBodies[0].rows].forEach((tr, i) => { if (counts[i].added) { tr.className = 'added'; tr.cells[3].classList.add('plus'); } });
  const foot = t.tBodies[0].insertRow(); foot.className = 'total'; ['Total', '', '', '+' + total.toLocaleString()].forEach((x, i) => { const td = h('td', x); if (i) td.className = 'n'; foot.appendChild(td); });
  const wrap = h('div', undefined, 'tablewrap'); wrap.appendChild(t);
  $('counts').className = ''; $('counts').replaceChildren(k, wrap);
  if (!total) $('counts').append(h('div', 'The file adds no new records. It may already be imported.', 'warnbox'));
}
$('csvBtn').onclick = () => download('migration-' + (S.file || 'result').replace(/\.xlsx$/i, '') + '.csv', ['Table,Before,After,Added'].concat(S.counts.map(c => [c.table, c.before, c.after, c.added].join(','))).join(String.fromCharCode(13, 10)), 'text/csv');
$('printBtn').onclick = () => window.print();
$('sqlBtn').onclick = async () => {
  const box = $('sqlBox'); if (!box.hidden) { box.hidden = true; $('sqlBtn').textContent = 'Preview SQL'; return; }
  try { const d = await api('/api/job/' + job + '/sql'); box.textContent = d.lines.join(String.fromCharCode(10)) + (d.truncated ? String.fromCharCode(10) + '... (first 150 lines of ' + mb(d.size) + ')' : ''); box.hidden = false; $('sqlBtn').textContent = 'Hide SQL'; }
  catch (e) { toast(e.message, 'err'); }
};

// ---------- academy snapshot ----------
async function snapshot() {
  const c = chosen(); $('snapBox').hidden = true; if (!c) return;
  try {
    const { counts } = await api('/api/snapshot', Object.assign(conn(), c));
    const filled = counts.filter(x => x.count); $('snapChips').replaceChildren(h('span', 'Current data', 'chip info'), ...(filled.length ? filled : [{ table: 'empty', count: 0 }]).map(x => h('span', x.table === 'empty' ? 'No records yet' : x.table.replace(/_/g, ' ') + ': ' + x.count.toLocaleString(), 'chip')));
    const w = $('snapWarn'); const total = filled.reduce((a, x) => a + x.count, 0);
    w.hidden = !total; w.textContent = 'This academy already holds ' + total.toLocaleString() + ' records. Check the file will not create duplicates.'; $('snapBox').hidden = false;
  } catch (e) { /* the academy list can still be used */ }
}

// ---------- connect / upload / run ----------
$('connect').onclick = async () => {
  reset(); busy(true); $('connect').prepend(h('span', '', 'spin')); say('connectMsg', 'Connecting...');
  try {
    const { academies, version, pg_dump } = await api('/api/connect', conn());
    FIELDS.forEach(f => localStorage.setItem('mig.'+f, $(f).value)); connected = true; S.version = version; S.pgdump = pg_dump;
    $('academy').replaceChildren(new Option('Choose the academy...', ''), ...academies.map(a => { const o = new Option(a.name + ' (' + a.code + ')', a.database); o.dataset.code = a.code; return o; }));
    const last = localStorage.getItem('mig.academy.' + $('host').value.trim()); if (last) $('academy').value = last;
    $('serverInfo').textContent = 'PostgreSQL ' + version; $('backup').checked = pg_dump;
    $('backupHint').textContent = pg_dump ? 'A restore command is shown after the import, in case you need to roll back.' : 'pg_dump was not found on this computer, so the automatic backup is unavailable. Take a backup another way first.';
    say('connectMsg', 'Connected. ' + academies.length + ' academy(ies) found.', 'good'); toast('Connected', 'ok'); snapshot();
  } catch (e) { connected = false; say('connectMsg', e.message, 'bad'); toast(e.message, 'err'); }
  $('connect').querySelector('.spin')?.remove(); busy(false);
};
$('academy').onchange = () => { reset(); if (chosen()) localStorage.setItem('mig.academy.' + $('host').value.trim(), $('academy').value); snapshot(); };
FIELDS.concat(['password']).forEach(f => $(f).oninput = () => { reset(); connected = false; $('academy').replaceChildren(); $('academy').disabled = true; $('serverInfo').textContent = ''; $('snapBox').hidden = true; say('connectMsg', 'Press Connect again.'); render(); });
$('backup').onchange = render;

function pickFile(file) { const d = new DataTransfer(); d.items.add(file); $('excel').files = d.files; $('excel').onchange(); }
$('excel').onchange = () => { reset(); const f = $('excel').files[0]; if (f) { $('dropText').replaceChildren(h('b', f.name), ' (' + mb(f.size) + ')'); S.file = f.name; render(); } };
['dragenter','dragover'].forEach(n => $('drop').addEventListener(n, e => { e.preventDefault(); $('drop').classList.add('over'); }));
['dragleave','drop'].forEach(n => $('drop').addEventListener(n, e => { e.preventDefault(); $('drop').classList.remove('over'); }));
$('drop').addEventListener('drop', e => { const f = e.dataTransfer.files[0]; if (!f) return; if (!/\.xlsx$/i.test(f.name)) return toast('Only .xlsx files are accepted.', 'err'); pickFile(f); });

async function runJob(commit) {
  say('runMsg', commit ? 'Importing...' : 'Running the test...');
  const data = await api('/api/run', Object.assign(conn(), chosen(), { job, commit, backup: commit && $('backup').checked, timeout: +$('timeout').value }));
  showCounts(data.counts, data.seconds); $('downloads').replaceChildren(links(job, ['pins','sql','excel']));
  if (data.backup) { S.backup = data.backup.name; S.backupSize = data.backup.size; }
  say('runMsg', (commit ? 'Imported and saved' : 'Test passed. Nothing is saved yet') + ' (' + data.seconds + ' s).', 'good');
  if (commit) { imported = true; toast('Import complete', 'ok'); finishBanner(data); }
  await refreshActivity();
}
function finishBanner(data) {
  const d = $('done'); d.hidden = false; d.replaceChildren(h('div', 'Import complete: ' + S.added.toLocaleString() + ' records added to ' + chosen().academy + '.', 'banner'));
  if (data.backup) {
    const c = chosen(), cmd = 'pg_restore --clean --if-exists --no-owner -h ' + $('host').value + ' -p ' + $('port').value + ' -U ' + $('user').value + ' -d ' + c.database + ' "' + data.backup.name + '"';
    const b = h('button', 'Copy restore command', 'ghost sm'); b.onclick = () => copy(cmd, 'Restore command copied');
    d.append(h('div', 'To roll back, download the backup from the files list or History and run:', 'hint'), h('div', cmd, 'cmd'), b);
    $('downloads').replaceChildren(links(job));
  }
}
$('upload').onclick = async () => {
  if (!chosen()) return say('uploadMsg', 'Connect and choose the academy first.', 'bad');
  const file = $('excel').files[0]; if (!file) return say('uploadMsg', 'Choose an Excel file.', 'bad');
  const name = file.name, note = $('note').value.trim(); reset(); S.file = name; S.note = note;
  busy(true); $('upload').prepend(h('span', '', 'spin')); say('uploadMsg', 'Reading the Excel file...');
  try {
    const form = new FormData(); form.append('excel', file); form.append('note', note);
    const data = await api('/api/upload', form); job = data.job; showLog(data.log);
    if (!data.ok) { say('uploadMsg', 'The Excel file has errors. Fix them and upload again.', 'bad'); $('log').hidden = false; $('logToggle').textContent = 'Hide log'; }
    else { say('uploadMsg', 'Excel file read. Check any warnings below.', 'good'); await runJob(false); tested = true; }
  } catch (e) { say(job ? 'runMsg' : 'uploadMsg', e.message, 'bad'); toast(e.message, 'err'); }
  $('upload').querySelector('.spin')?.remove(); busy(false); $('retest').hidden = !job; await refreshActivity(); updateCount();
};
$('retest').onclick = async () => {
  busy(true); tested = false;
  try { await runJob(false); tested = true; } catch (e) { say('runMsg', e.message, 'bad'); toast(e.message, 'err'); }
  busy(false); updateCount();
};
$('import').onclick = async () => {
  const c = chosen();
  const ok = await confirmBox({ title: 'Import into ' + c.academy + '?', ok: 'Import now', danger: true, type: c.code,
    body: 'This saves ' + (S.added || 0).toLocaleString() + ' records permanently' + ($('backup').checked ? ' (a backup is taken first)' : ' - no backup will be taken') + '. Type the academy code (' + c.code + ') to confirm.' });
  if (!ok) return;
  busy(true); $('import').prepend(h('span', '', 'spin'));
  try { await runJob(true); } catch (e) { say('runMsg', e.message, 'bad'); toast(e.message, 'err'); }
  $('import').querySelector('.spin')?.remove(); busy(false); $('retest').hidden = imported; updateCount();
};

// ---------- history ----------
let allJobs = [], storage = 0;
async function updateCount() { try { const d = await api('/api/history'); $('hCnt').textContent = d.jobs.length; } catch (e) { /* ignore */ } }
async function loadHistory() { const d = await api('/api/history'); allJobs = d.jobs; storage = d.storage; $('hCnt').textContent = allJobs.length; renderHistory(); }
function renderHistory() {
  const q = $('hSearch').value.trim().toLowerCase(), st = $('hStatus').value;
  const jobs = allJobs.filter(j => (!st || j.state === st) && (!q || [j.file, j.academy, j.note].join(' ').toLowerCase().includes(q)));
  $('hInfo').textContent = jobs.length + ' of ' + allJobs.length + ' \u00b7 ' + mb(storage) + ' on disk';
  if (!jobs.length) { $('history').replaceChildren(h('div', allJobs.length ? 'No uploads match.' : 'No uploads yet.', 'mut')); $('history').firstChild.style.padding = '20px'; return; }
  const t = table(['Updated','File','Academy','Status','Added','Size','Files',''], jobs.map(j => {
    const added = j.counts ? j.counts.reduce((a, c) => a + c.added, 0) : null;
    const state = h('span', j.state + (j.error ? ': ' + j.error.slice(0, 60) : ''), 'badge ' + (/fail|error/i.test(j.state) ? 'fail' : j.state.replace(/ /g, '.')));
    const file = h('span'); file.append(h('b', j.file)); if (j.note) file.append(h('div', j.note, 'hint'));
    const kinds = ['excel','sql','pins','backup'].filter(k => k === 'excel' || (k === 'sql' ? j.has_sql : k === 'pins' ? j.has_pins : j.has_backup));
    const act = h('span');
    const det = h('button', 'Activity', 'ghost sm'); det.onclick = () => toggleDetails(det, j); act.append(det, ' ');
    if (j.has_sql && j.state !== 'Imported') { const b = h('button', 'Use again', 'ghost sm'); b.onclick = () => reuse(j); act.append(b, ' '); }
    const d = h('button', 'Delete', 'ghost sm'); d.onclick = () => removeJob(j); act.append(d);
    return [j.updated, file, j.academy || '-', state, added == null ? '-' : '+' + added.toLocaleString(), mb(j.size), links(j.job, kinds), act]; }), [4,5]);
  $('history').replaceChildren(t);
}
function toggleDetails(btn, j) {
  const tr = btn.closest('tr'), next = tr.nextSibling;
  if (next && next.classList.contains('detail')) { next.remove(); return; }
  const row = h('tr', undefined, 'detail'), td = h('td'); td.colSpan = 8; const ul = h('ul', undefined, 'timeline'); ul.style.padding = '8px 14px 0';
  (j.events || [{ t: j.updated, text: j.state }]).forEach(e => { const li = h('li', e.text); li.prepend(h('time', e.t)); ul.appendChild(li); }); td.appendChild(ul); row.appendChild(td); tr.after(row);
}
async function reuse(j) {
  if (!chosen()) { view('new'); return toast('Connect and choose the academy first, then use this upload again.', 'err'); }
  view('new'); reset(); busy(true);
  try { const d = await api('/api/job/' + j.job); job = j.job; S.file = d.file; S.note = d.note; $('dropText').replaceChildren(h('b', d.file), ' (earlier upload)'); showLog(d.log || '');
    say('uploadMsg', 'Earlier upload loaded. Running a test on the chosen academy...', 'good'); await runJob(false); tested = true; }
  catch (e) { say('runMsg', e.message, 'bad'); toast(e.message, 'err'); }
  busy(false); $('retest').hidden = !job; await refreshActivity();
}
async function removeJob(j) {
  if (!await confirmBox({ title: 'Delete this upload?', body: 'Removes ' + j.file + ' with its SQL, PIN list and backup from this computer. The academy data is not touched.', ok: 'Delete', danger: true })) return;
  try { await api('/api/delete', { job: j.job }); toast('Deleted', 'ok'); if (j.job === job) reset(); loadHistory(); } catch (e) { toast(e.message, 'err'); }
}
$('hClean').onclick = async () => {
  const days = h('select'); [7, 30, 90].forEach(n => days.append(new Option('Older than ' + n + ' days', n))); days.value = 30;
  const incl = h('label', undefined, 'chk'), cb = h('input'); cb.type = 'checkbox'; incl.append(cb, 'Also delete imported jobs (removes their backups)');
  const box = h('div'); box.append(days, incl);
  if (!await confirmBox({ title: 'Clean up old uploads', body: 'Frees disk space by deleting old uploads, SQL files, PIN lists and backups from this computer.', ok: 'Delete', danger: true, extra: box })) return;
  try { const r = await api('/api/cleanup', { days: +days.value, include_imported: cb.checked }); toast(r.removed + ' upload(s) deleted, ' + mb(r.freed) + ' freed', 'ok'); loadHistory(); } catch (e) { toast(e.message, 'err'); }
};
$('hCsv').onclick = () => { const q = s => '"' + String(s ?? '').replace(/"/g, '""') + '"';
  download('migration-history.csv', [['Updated','File','Reference','Academy','Status','Records added','Error'].map(q).join(',')].concat(allJobs.map(j => [j.updated, j.file, j.note, j.academy, j.state, j.counts ? j.counts.reduce((a, c) => a + c.added, 0) : '', j.error].map(q).join(','))).join(String.fromCharCode(13, 10)), 'text/csv'); };
['hSearch','hStatus'].forEach(i => $(i).oninput = renderHistory); $('hRefresh').onclick = loadHistory;
window.addEventListener('beforeunload', e => { if (busyNow) { e.preventDefault(); e.returnValue = ''; } });
loadProfiles(); render(); updateCount();
</script></body></html>
"""

if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Excel data migration web page")
    parser.add_argument("--port", type=int, default=PORT)
    PORT = parser.parse_args().port
    WORK.mkdir(exist_ok=True)
    print(f"Open http://127.0.0.1:{PORT}  (Ctrl+C to stop)")
    app.run(host="127.0.0.1", port=PORT, debug=False)

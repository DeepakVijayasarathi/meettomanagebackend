#!/usr/bin/env python3
"""Turn the filled "Data Migration" Excel file into a SQL file for ONE academy (tenant) database.

    python excel_to_sql.py "Data Migration.xlsx"

Writes next to the Excel file:
    <name>.sql        run it on the academy's database (not the master database)
    <name>-pins-<time>.csv   the login PIN of each teacher / parent  (keep private)

The SQL runs in one transaction and only adds what is missing, so a later, bigger Excel file can be
run again: new rows are added and higher "Amount Paid" values are recorded as extra payments.

Needs:  pip install openpyxl bcrypt      (Windows also: pip install tzdata)
"""
import argparse
import csv
import datetime as dt
import os
import re
import secrets
import sys
import uuid
from zoneinfo import ZoneInfo

import bcrypt
import openpyxl

ZONES = {
    "india": "Asia/Kolkata", "united states": "America/New_York", "united kingdom": "Europe/London",
    "canada": "America/Toronto", "australia": "Australia/Sydney", "new zealand": "Pacific/Auckland",
    "united arab emirates": "Asia/Dubai", "saudi arabia": "Asia/Riyadh", "qatar": "Asia/Qatar", "kuwait": "Asia/Kuwait",
    "oman": "Asia/Muscat", "bahrain": "Asia/Bahrain", "singapore": "Asia/Singapore", "malaysia": "Asia/Kuala_Lumpur",
    "sri lanka": "Asia/Colombo", "nepal": "Asia/Kathmandu", "bangladesh": "Asia/Dhaka", "pakistan": "Asia/Karachi",
    "philippines": "Asia/Manila", "indonesia": "Asia/Jakarta", "hong kong": "Asia/Hong_Kong",
    "south africa": "Africa/Johannesburg", "ireland": "Europe/Dublin", "germany": "Europe/Berlin",
    "france": "Europe/Paris", "netherlands": "Europe/Amsterdam",
}
WEEKDAYS = {}
for number, names in enumerate(["mon monday", "tue tues tuesday", "wed wednesday", "thu thur thurs thurday thursday",
                                "fri friday", "sat saturday", "sun sunday"]):
    WEEKDAYS.update({name: number for name in names.split()})
EMAIL = re.compile(r"^[^@\s]+@[^@\s]+\.[^@\s]+$")
NS = uuid.UUID("6f1c2b3a-9d4e-4f5a-8b7c-1a2b3c4d5e6f")

errors, warnings = [], []


def text(value):
    if value is None:
        return ""
    if isinstance(value, float) and value.is_integer():
        value = int(value)
    return str(value).strip()


def number(value):
    try:
        return float(text(value).replace(",", "").replace("₹", ""))
    except ValueError:
        return None


def q(value):
    """SQL literal. Strings are quoted and escaped (standard_conforming_strings is set in the file)."""
    if value is None:
        return "NULL"
    if isinstance(value, bool):
        return "true" if value else "false"
    if isinstance(value, (int, float)):
        return str(int(value)) if float(value).is_integer() else f"{value:.2f}"
    return "'" + str(value).replace("\x00", "").replace("'", "''") + "'"


def new_id(*parts):
    return str(uuid.uuid5(NS, "|".join(str(p).lower() for p in parts)))


def split_name(full):
    parts = full.split(None, 1)
    return parts[0], parts[1].strip() if len(parts) > 1 else ""


def words_key(name):
    """'Grammer & Creative Writing' and 'creative writing + grammar' are the same course."""
    words = re.split(r"[^a-z0-9]+", name.lower().replace("grammer", "grammar"))
    return " ".join(sorted(w for w in words if w and w != "and"))


def rows(book, sheet):
    if sheet not in book.sheetnames:
        sys.exit(f"Sheet '{sheet}' is missing.")
    table = book[sheet].iter_rows(values_only=True)
    header = [text(h).lower() for h in next(table)]
    for index, values in enumerate(table, start=2):
        row = {h: v for h, v in zip(header, values) if h}
        yield index, row


def parse_time(value):
    if isinstance(value, dt.datetime):
        return value.time()
    if isinstance(value, dt.time):
        return value
    if isinstance(value, float) and 0 <= value < 1:
        return (dt.datetime.min + dt.timedelta(days=value)).time()
    raw = text(value).upper().replace(" ", "")
    for pattern in ("%I:%M%p", "%I%p", "%H:%M", "%H:%M:%S"):
        try:
            return dt.datetime.strptime(raw, pattern).time()
        except ValueError:
            pass
    return None


def schedule(row_number, days_text, time_value):
    """Returns {weekday: time}. Days with their own time are written 'Tuesday [8:15 PM] & Wednesday [6:15 PM]'."""
    where = f"4 Students row {row_number}"
    result, bracketed = {}, "[" in days_text
    suffixes = re.findall(r"[AaPp][Mm]", text(time_value))
    for match in re.finditer(r"([^\[\]]*)(?:\[([^\]]*)\]|$)", days_text):
        if not match.group(0).strip():
            continue
        found = []
        for token in re.split(r"[,&+/;\s]+|\band\b", match.group(1), flags=re.I):
            if not token:
                continue
            if token.rstrip(".").lower() in WEEKDAYS:
                found.append(WEEKDAYS[token.rstrip(".").lower()])
            else:
                errors.append(f"{where}: '{token}' is not a weekday.")
        if not bracketed:
            result.update({day: None for day in found})
        elif match.group(2) is not None:
            own = match.group(2).strip()
            if not re.search(r"[AaPp][Mm]", own) and suffixes:
                own += suffixes[-1]
            when = parse_time(own)
            if not found or when is None:
                errors.append(f"{where}: check the day and time in [{match.group(2).strip()}].")
            else:
                result.update({day: when for day in found})
        elif found:
            errors.append(f"{where}: give every day its own time in [ ].")
    if not bracketed:
        when = parse_time(time_value)
        if when is None:
            errors.append(f"{where}: Class Time is not a time.")
        result = {day: when for day in result}
    if not result:
        errors.append(f"{where}: Class Days has no weekday.")
    return dict(sorted(result.items()))


def read(path):
    book = openpyxl.load_workbook(path, data_only=True)

    country = text(book["1 Academy"]["A2"].value) if "1 Academy" in book.sheetnames else ""
    if country.lower() not in ZONES:
        errors.append("1 Academy: pick a country in cell A2.")

    courses = {}
    for n, r in rows(book, "2 Courses"):
        name = text(r.get("course name"))
        if not name:
            continue
        kind = text(r.get("class type")).title()
        minutes, total, fee = (number(r.get(k)) for k in ("minutes per class", "total classes in course", "course fee"))
        subject = text(r.get("subject"))
        if kind not in ("Individual", "Group") or not subject or not minutes or not total or fee is None:
            errors.append(f"2 Courses row {n}: fill Subject, Class Type, Minutes, Total Classes and Course Fee.")
            continue
        courses[words_key(name)] = dict(name=name, subject=subject, type=kind, minutes=int(minutes), total=int(total), fee=fee)

    staff = []
    for n, r in rows(book, "3 Staff"):
        name, email, role = text(r.get("staff name")), text(r.get("staff email")).lower(), text(r.get("role"))
        if not name and not email:
            continue
        roles = {"teacher": "Teacher", "subadmin": "SubAdmin", "admissionteam": "AdmissionTeam"}
        key = role.replace(" ", "").lower()
        if key in ("admin", "superadmin"):
            warnings.append(f"3 Staff row {n}: {name} skipped, the administrator is created with the academy.")
        elif not EMAIL.match(email) or key not in roles:
            errors.append(f"3 Staff row {n}: check the email and Role.")
        else:
            staff.append(dict(name=name, email=email, phone=text(r.get("staff phone")) or None, role=roles[key]))

    teachers = [s for s in staff if s["role"] == "Teacher"]
    students, seen = [], set()
    for n, r in rows(book, "4 Students"):
        student = text(r.get("student name"))
        if not student:
            continue
        parent, email, phone = text(r.get("parent name")), text(r.get("parent email")).lower(), text(r.get("parent phone"))
        if not parent or not EMAIL.match(email):
            warnings.append(f"4 Students row {n}: {student} SKIPPED, parent name or email is missing. Add it and run again.")
            continue
        course = courses.get(words_key(text(r.get("course"))))
        if not course:
            errors.append(f"4 Students row {n}: course '{text(r.get('course'))}' is not in sheet 2.")
            continue
        written = text(r.get("teacher")).lower()
        match = [t for t in teachers if t["name"].lower() == written] or \
                [t for t in teachers if split_name(t["name"])[0].lower() == written]
        if len(match) != 1:
            errors.append(f"4 Students row {n}: teacher '{written}' is not (uniquely) in sheet 3.")
            continue
        done, paid = number(r.get("classes done")), number(r.get("amount paid"))
        agreed, monthly = number(r.get("fee agreed")), number(r.get("per month classes"))
        fee = agreed if agreed is not None else course["fee"]
        block = int(monthly) if monthly else course["total"]
        if done is None or paid is None:
            errors.append(f"4 Students row {n}: fill Classes Done and Amount Paid "
                          "(if Amount Paid is a formula, open and save the file in Excel).")
            continue
        if done > block or paid > fee or paid < 0:
            errors.append(f"4 Students row {n}: Classes Done or Amount Paid is more than allowed.")
            continue
        due = r.get("payment due date")
        if due is not None and not isinstance(due, dt.datetime):
            errors.append(f"4 Students row {n}: Payment Due Date is not a date.")
            continue
        key = (email, student.lower(), course["name"].lower())
        if key in seen:
            errors.append(f"4 Students row {n}: {student} is listed twice for this course.")
            continue
        seen.add(key)
        students.append(dict(row=n, student=student, parent=parent, email=email, phone=phone or None, course=course,
                             teacher=match[0], times=schedule(n, text(r.get("class days")), r.get("class time")),
                             left=block - int(done), fee=fee, paid=paid, due=due.date() if due else None))

    staff_emails = {s["email"] for s in staff}
    for s in students:
        if s["email"] in staff_emails:
            errors.append(f"4 Students row {s['row']}: the parent email is also a staff email.")
    return ZONES.get(country.lower()), courses, staff, students


def batches_of(students):
    """Group course: same course, teacher, days and times share a batch. Individual: one batch per student."""
    plans = {}
    short = "Mon Tue Wed Thu Fri Sat Sun".split()
    for s in students:
        days = " ".join(short[d] for d in s["times"])
        times = " / ".join(dict.fromkeys(t.strftime("%I:%M %p").lstrip("0") for t in s["times"].values()))
        first = split_name(s["teacher"]["name"])[0]
        if s["course"]["type"] == "Group":
            name = f"{s['course']['name']} - {first} - {days} {times}"
        else:
            name = f"{s['course']['name']} - {s['student']} ({split_name(s['parent'])[0]}) - {days} {times}"
        plans.setdefault(name[:150], []).append(s)
    return plans


def build(zone, courses, staff, students):
    tz = ZoneInfo(zone)
    today = dt.datetime.now(tz).date()
    out, pins = [], []
    add = out.append
    now = "now()"

    def insert(table, values, unless):
        columns = ", ".join(values) + ", created_at_utc, is_deleted"
        data = ", ".join(values.values()) + f", {now}, false"
        add(f"INSERT INTO {table} ({columns})\nSELECT {data}\nWHERE {unless};")

    def dept(name):
        return f"(SELECT id FROM departments WHERE lower(name)=lower({q(name)}) AND NOT is_deleted LIMIT 1)"

    def course_id(name):
        return f"(SELECT id FROM courses WHERE lower(name)=lower({q(name)}) AND NOT is_deleted LIMIT 1)"

    def user_id(email):
        return f"(SELECT id FROM users WHERE lower(email)={q(email)} LIMIT 1)"

    def parent_id(email):
        return f"(SELECT id FROM parent_profiles WHERE user_id={user_id(email)} LIMIT 1)"

    def child_id(s):
        first, last = split_name(s["student"])
        return (f"(SELECT id FROM children WHERE parent_profile_id={parent_id(s['email'])} AND lower(first_name)=lower({q(first)}) "
                f"AND lower(last_name)=lower({q(last)}) AND NOT is_deleted LIMIT 1)")

    def user(full, email, phone, role):
        first, last = split_name(full)
        pin = f"{secrets.randbelow(10000):04d}"
        hashed = bcrypt.hashpw(pin.encode(), bcrypt.gensalt(11)).decode()
        insert("users", dict(id=q(new_id("user", email)), email=q(email), pin_hash=q(hashed), first_name=q(first[:100]),
                             last_name=q(last[:100]), phone=q(phone[:20] if phone else None), role=q(role), status=q("Active"),
                             time_zone_id=q(zone), failed_login_attempts="0"),
               f"NOT EXISTS (SELECT 1 FROM users WHERE lower(email)={q(email)})")
        pins.append((full, role, email, pin))

    used = [c for c in courses.values() if any(s["course"] is c for s in students)]
    for c in courses.values():
        d = c["subject"]
        insert("departments", dict(id=q(new_id("dept", d)), name=q(d), is_active="true"),
               f"NOT EXISTS (SELECT 1 FROM departments WHERE lower(name)=lower({q(d)}))")
        insert("course_categories", dict(id=q(new_id("cat", d)), name=q(d), department_id=dept(d)),
               f"NOT EXISTS (SELECT 1 FROM course_categories WHERE department_id={dept(d)} AND lower(name)=lower({q(d)}))")
        category = f"(SELECT id FROM course_categories WHERE department_id={dept(d)} AND lower(name)=lower({q(d)}) LIMIT 1)"
        insert("courses", dict(id=q(new_id("course", c["name"])), name=q(c["name"]), course_category_id=category,
                               department_id=dept(d), type=q(c["type"]), duration_minutes=q(c["minutes"]),
                               price=q(c["fee"]), total_sessions=q(c["total"]), is_active="true"),
               f"NOT EXISTS (SELECT 1 FROM courses WHERE lower(name)=lower({q(c['name'])}) AND NOT is_deleted)")

    # Stop (and roll everything back) if fees cannot be recorded.
    for subject in sorted({c["subject"] for c in used}):
        add(f"""DO $$ BEGIN
  IF NOT EXISTS (SELECT 1 FROM payment_accounts WHERE department_id={dept(subject)} AND is_active AND NOT is_deleted) THEN
    RAISE EXCEPTION '%', {q(f"Add an active payment account for {subject} (Billing > Payment accounts), then run this file again.")};
  END IF;
END $$;""")

    for t in staff:
        user(t["name"], t["email"], t["phone"], t["role"])
        if t["role"] == "Teacher":
            insert("teacher_profiles", dict(id=q(new_id("teacher", t["email"])), user_id=user_id(t["email"])),
                   f"NOT EXISTS (SELECT 1 FROM teacher_profiles WHERE user_id={user_id(t['email'])})")

    parents = {}
    for s in students:
        parents.setdefault(s["email"], s)
    for email, s in parents.items():
        user(s["parent"], email, s["phone"], "Parent")
        insert("parent_profiles", dict(id=q(new_id("parent", email)), user_id=user_id(email), enrollment_form_completed="false"),
               f"NOT EXISTS (SELECT 1 FROM parent_profiles WHERE user_id={user_id(email)})")

    for s in students:
        first, last = split_name(s["student"])
        insert("children", dict(id=q(new_id("child", s["email"], s["student"])), parent_profile_id=parent_id(s["email"]),
                                first_name=q(first[:100]), last_name=q(last[:100]), is_active="true"), f"{child_id(s)} IS NULL")

    busy = {}  # (teacher, weekday) -> [(start minute, end minute)]
    for name, members in batches_of(students).items():
        head = members[0]
        course, teacher = head["course"], head["teacher"]
        batch = f"(SELECT id FROM batches WHERE name={q(name)} AND course_id={course_id(course['name'])} AND NOT is_deleted LIMIT 1)"

        def enrolled(s):
            return (f"EXISTS (SELECT 1 FROM batch_enrollments e JOIN batches b ON b.id=e.batch_id "
                    f"WHERE e.child_id={child_id(s)} AND b.course_id={course_id(course['name'])} AND NOT e.is_deleted)")

        teacher_profile = f"(SELECT id FROM teacher_profiles WHERE user_id={user_id(teacher['email'])} LIMIT 1)"
        capacity = 1 if course["type"] == "Individual" else max(len(members), 6)
        insert("batches", dict(id=q(new_id("batch", name)), course_id=course_id(course["name"]),
                               teacher_profile_id=teacher_profile, name=q(name), capacity=q(capacity), status=q("Active"),
                               start_date=q(today.isoformat()), payment_plan_type=q("FullPaymentDone")),
               f"{batch} IS NULL AND NOT (" + " AND ".join(enrolled(s) for s in members) + ")")
        for s in members:
            insert("batch_enrollments", dict(id=q(new_id("enrol", name, s["email"], s["student"])), batch_id=batch,
                                             child_id=child_id(s), status=q("Active")),
                   f"{batch} IS NOT NULL AND NOT {enrolled(s)}")
        if course["type"] == "Group":
            add(f"UPDATE batches SET capacity=(SELECT count(*) FROM batch_enrollments WHERE batch_id={batch} AND status='Active')\n"
                f" WHERE id={batch} AND capacity<(SELECT count(*) FROM batch_enrollments WHERE batch_id={batch} AND status='Active');")

        # Upcoming classes: only the ones still owed, unless the teacher is already busy at that time.
        slots = [(d, t.hour * 60 + t.minute) for d, t in head["times"].items()]
        if any(a < end and start < a + course["minutes"] for d, a in slots for start, end in busy.get((teacher["email"], d), [])):
            warnings.append(f"4 Students row {head['row']}: {teacher['name']} already has a class then; no schedule created.")
            continue
        for d, a in slots:
            busy.setdefault((teacher["email"], d), []).append((a, a + course["minutes"]))
        left = max(s["left"] for s in members)
        values, day = [], today + dt.timedelta(days=1)
        while len(values) < left:
            if day.weekday() in head["times"]:
                start = dt.datetime.combine(day, head["times"][day.weekday()], tz).astimezone(dt.timezone.utc)
                end = start + dt.timedelta(minutes=course["minutes"])
                values.append(f"({q(new_id('session', name, start.isoformat()))}::uuid, {q(start.isoformat())}::timestamptz, "
                              f"{q(end.isoformat())}::timestamptz, {q('trn-' + uuid.uuid4().hex)})")
            day += dt.timedelta(days=1)
        if values:
            add("INSERT INTO class_sessions (id, batch_id, teacher_profile_id, type, status, scheduled_start_at_utc, "
                "scheduled_end_at_utc, meeting_room_id, carry_forward_count, created_at_utc, is_deleted)\n"
                f"SELECT v.id, {batch}, {teacher_profile}, 'Regular', 'Scheduled', v.s, v.e, v.room, 0, {now}, false\n"
                "FROM (VALUES\n  " + ",\n  ".join(values) + "\n) AS v(id, s, e, room)\n"
                f"WHERE {batch} IS NOT NULL AND NOT EXISTS (SELECT 1 FROM class_sessions WHERE batch_id={batch});")

    for s in students:
        if s["fee"] <= 0:
            continue
        course = s["course"]
        key = new_id("invoice", s["email"], s["student"], course["name"])
        mine = f"child_id={child_id(s)} AND course_id={course_id(course['name'])} AND status<>'Cancelled' AND NOT is_deleted"
        account = f"(SELECT id FROM payment_accounts WHERE department_id={dept(course['subject'])} AND is_active AND NOT is_deleted LIMIT 1)"
        due = s["due"] or today + dt.timedelta(days=7)
        insert("invoices", dict(id=q(key), invoice_number=q("INV-MIG-" + key.replace("-", "")[:12].upper()),
                                parent_profile_id=parent_id(s["email"]), child_id=child_id(s), course_id=course_id(course["name"]),
                                department_id=dept(course["subject"]), payment_account_id=account, amount=q(s["fee"]),
                                amount_paid="0", discount_amount="0", currency=q("INR"), status=q("Pending"),
                                due_date=q(due.isoformat()), issued_at_utc=now, is_auto_generated="false"),
               f"NOT EXISTS (SELECT 1 FROM invoices WHERE {mine})")
        if s["paid"] > 0:
            paid = q(s["paid"])
            add("INSERT INTO payment_transactions (id, invoice_id, payment_account_id, amount, currency, status, paid_at_utc, created_at_utc, is_deleted)\n"
                f"SELECT gen_random_uuid(), id, payment_account_id, {paid}-amount_paid, currency, 'Success', {now}, {now}, false\n"
                f"FROM invoices WHERE {mine} AND amount_paid<{paid} AND {paid}<=amount;")
            add(f"UPDATE invoices SET amount_paid={paid}, status=CASE WHEN {paid}>=amount THEN 'Paid' ELSE 'PartiallyPaid' END,\n"
                f"  paid_at_utc=CASE WHEN {paid}>=amount THEN {now} ELSE paid_at_utc END, updated_at_utc={now}\n"
                f" WHERE {mine} AND amount_paid<{paid} AND {paid}<=amount;")

    header = ("-- Run on the ACADEMY database. All or nothing: any error rolls everything back.\n"
              "\\set ON_ERROR_STOP on\n"  # psql only
              "SET standard_conforming_strings = on;\nBEGIN;\n")
    return header + "\n\n".join(out) + "\n\nCOMMIT;\n", pins


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("excel")
    parser.add_argument("--no-psql-commands", action="store_true", help="for pgAdmin / DBeaver: leave out the \\set line")
    args = parser.parse_args()

    zone, courses, staff, students = read(args.excel)
    for line in warnings:
        print("WARNING", line)
    if errors:
        for line in errors:
            print("ERROR  ", line)
        sys.exit(f"\n{len(errors)} error(s). Fix the Excel file and run again. No SQL was written.")

    seen = len(warnings)
    sql, pins = build(zone, courses, staff, students)
    for line in warnings[seen:]:
        print("WARNING", line)
    if args.no_psql_commands:
        sql = sql.replace("\\set ON_ERROR_STOP on\n", "")

    base = os.path.splitext(args.excel)[0]
    with open(base + ".sql", "w", encoding="utf-8", newline="\n") as handle:
        handle.write(sql)
    pins_file = f"{base}-pins-{dt.datetime.now():%Y%m%d-%H%M%S}.csv"  # never overwrite an earlier PIN list
    with open(pins_file, "w", encoding="utf-8-sig", newline="") as handle:
        writer = csv.writer(handle)
        writer.writerow(["Name", "Role", "Email", "PIN (only for accounts this SQL creates)"])
        writer.writerows(pins)

    fees, paid = sum(s["fee"] for s in students), sum(s["paid"] for s in students)
    print(f"\nTime zone {zone} | staff {len(staff)} | parents {len({s['email'] for s in students})} | enrolments {len(students)}")
    print(f"Fees {fees:,.0f} | paid {paid:,.0f} | unpaid {fees - paid:,.0f}")
    print(f"SQL : {base}.sql\nPINs: {pins_file}")


if __name__ == "__main__":
    main()

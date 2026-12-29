# Dates and times

TaskRite works with three kinds of values. Before you add a column or a field, decide which kind it is.

| Kind | Examples | Stored as | Shown as |
| --- | --- | --- | --- |
| Moment | created, sent, resolved, start of a meeting | `datetime` on the clock of UTC+03:00, or UTC where the name ends in `Utc` | Time zone of the reader's device |
| Calendar day | due date, sprint dates, day of a time entry, all-day event | The day itself | The same day everywhere |
| "Today" | due today, days of the dashboard, day of a sprint point | Not stored | Time zone of the installation |

## The time zone of the installation

`Installation:TimeZone` (`TASKRITE_TIME_ZONE` with Docker Compose) names it, for example `America/New_York`. Without it the API uses UTC. IANA and Windows names are accepted, and an unknown name stops the start.

It decides:

- which tasks are due today or overdue, and when their reminders are sent
- when an all-day event starts, for its reminder
- the days of the dashboard, sprint burndowns, delivery control, audit log filters and "resolved today" of the support queue
- the times in e-mails and notifications, which name the zone
- how a calendar time without an offset is read when a client sends one

Changing it converts nothing. Moments stay the same moments; only the days they are counted on change. Sprint points already recorded keep their day.

In code, take it from `InstallationTimeZone.From(configuration)` or inject `InstallationTimeZone`. `InstallationSqlTime` has the SQL for both databases.

## How moments are stored

Most business tables keep moments in columns without an offset, on the clock of UTC+03:00. This is a storage format and does not depend on the installation, the server or the database host. It exists because TaskRite began with a database in Turkey, and converting it would rewrite every row of existing installations.

- Write with `TurkeyTime.Now` or, in SQL, `TurkeySqlTime.Now`.
- To compare a column with a local day, convert the bounds of the day with `InstallationTimeZone.ToStored`. Do not convert the column: that prevents the use of an index.
- Audit, checkout, outboxes, leases and every column whose name ends in `Utc` are in UTC. Use UTC for new tables.

## In the API

`BusinessTimestampJson` adds the offset to moments in HTTP and SignalR responses, so clients never have to guess. It knows them by name (`...At`, `...Utc`, `Timestamp` and a few older names). Other dates leave as they are stored, without an offset.

Calendar events have both kinds in the same fields. With a time, `startDateTime` and `endDateTime` are moments: responses are in UTC, and requests should carry an offset. All-day events are calendar days without an offset. The event list takes the reader's `timeZone`, so that "this week" means the reader's week.

## In the web client

`src/lib/format/businessTime.ts` has one function for each kind: `parseBusinessTimestamp` and `localDayKey` for moments, `calendarDay` and `formatCalendarDay` for calendar days. Never pass a due date to `new Date()`: it moves to another day west of Greenwich.

## Known limit

"Due today" on the server follows the installation, in the browser it follows the device. For someone who works in a distant time zone the two can differ for some hours of the day.

Some columns have a default that uses the clock of the database host. Always write the time explicitly, as described above.

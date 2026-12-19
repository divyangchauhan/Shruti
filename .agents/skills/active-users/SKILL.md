---
name: active-users
description: Calculate Shruti DAU, WAU, and MAU from PostHog app_active pings. Use when checking active users or PostHog usage metrics.
---

# Shruti Active Users (DAU / WAU / MAU)

Calculate Shruti's daily, weekly, and monthly active users from PostHog EU using the user's logged-in browser session.

## Metric rules

Shruti sends at most one `app_active` event per installation per UTC day with a fresh random `distinct_id` per request (`$process_person_profile: false`). Event schema and period logic live in `src/Shruti.Storage/Analytics/PostHogPayloadBuilder.cs` and `src/Shruti.Storage/Analytics/AnalyticsPingPlanner.cs`.

Because `distinct_id` is per-request, **flag-filtered event counts** are the authoritative active-user counts:

- **DAU** (UTC day `YYYY-MM-DD`): count of `app_active` where `properties.daily === true`.
- **WAU** (ISO week `YYYY-Www`, Mon–Sun UTC): count of `app_active` where `properties.weekly === true`.
- **MAU** (UTC calendar month `YYYY-MM`): count of `app_active` where `properties.monthly === true`.
- **New vs. returning**: `properties.first_seen === true` marks a first-ever installation ping; `properties.days_since_last_active` gives the return gap in UTC days.
- **Target project**: PostHog EU (`https://eu.posthog.com`), Shruti project ID **`372512`**. Target `372512` explicitly — PostHog can open onto a sibling project in the same org (such as Mushak `401675`). Query sibling projects only when requested.
- **Event scope**: Use `app_active` exclusively for active-user math; `dictation_finished` is an opt-in per-dictation log with per-event random IDs.

## Steps

### 1. Attach to the authenticated PostHog session

1. Call `preview_status`.
2. Reuse an existing `eu.posthog.com` tab if one is open; otherwise call `preview_open` on `https://eu.posthog.com/project/372512/home` and track the `tabId` you opened.
3. Verify authentication with a read-only `fetch('/api/users/@me/')` in `preview_evaluate` (or `preview_snapshot`). If redirected to sign-in or returning `401`/`403`, stop and ask the user to log into PostHog in the browser.

**Done when:** You have a `tabId` on `eu.posthog.com` with a confirmed authenticated session.

### 2. Fetch and aggregate `app_active` events

Pick the UTC window `after` from the request (default: start of the previous UTC month, covering recent DAU, WAU, and current + prior MAU).

Run this read-only paginated aggregation in `preview_evaluate` (aggregating in-page keeps the return payload well under the 64 KB limit):

```js
(async () => {
  const pid = 372512;
  const now = new Date();
  const after = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() - 1, 1)).toISOString();

  function isoWeek(d) {
    const dt = new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate()));
    const day = dt.getUTCDay() || 7;
    dt.setUTCDate(dt.getUTCDate() + 4 - day);
    const yearStart = new Date(Date.UTC(dt.getUTCFullYear(), 0, 1));
    const week = Math.ceil((((dt - yearStart) / 86400000) + 1) / 7);
    return `${dt.getUTCFullYear()}-W${String(week).padStart(2, '0')}`;
  }

  let url = `/api/projects/${pid}/events/?event=app_active&limit=100&after=${encodeURIComponent(after)}`;
  const byDay = {}, byWeek = {}, byMonth = {}, versions = {};
  let totalEvents = 0, pages = 0;
  const maxPages = 50;

  while (url && pages < maxPages) {
    const res = await fetch(url);
    if (!res.ok) throw new Error(`HTTP ${res.status}`);
    const data = await res.json();
    for (const e of (data.results || [])) {
      totalEvents++;
      const dt = new Date(e.timestamp);
      const p = e.properties || {};
      const day = dt.toISOString().slice(0, 10);
      const week = isoWeek(dt);
      const month = day.slice(0, 7);

      byDay[day] ??= { dau: 0, newUsers: 0, returning: 0 };
      if (p.daily) {
        byDay[day].dau++;
        if (p.first_seen) byDay[day].newUsers++;
        else byDay[day].returning++;
      }

      byWeek[week] ??= { wau: 0, newUsers: 0 };
      if (p.weekly) byWeek[week].wau++;
      if (p.first_seen) byWeek[week].newUsers++;

      byMonth[month] ??= { mau: 0, newUsers: 0 };
      if (p.monthly) byMonth[month].mau++;
      if (p.first_seen) byMonth[month].newUsers++;

      const vk = `${p.app_version || 'unknown'} (${p.channel || 'unknown'})`;
      versions[vk] = (versions[vk] || 0) + 1;
    }
    url = data.next ? (() => { const u = new URL(data.next, location.origin); return u.pathname + u.search; })() : null;
    pages++;
  }

  return { after, totalEvents, pages, truncated: !!url, byDay, byWeek, byMonth, versions };
})()
```

**Done when:** `truncated === false` (every page exhausted through `next === null`), with complete `byDay`, `byWeek`, `byMonth`, and `versions` maps. If `truncated === true` (5,000+ events in the window), run a PostHog SQL/HogQL aggregation over `events` filtered by `event = 'app_active'` to obtain exact totals.

### 3. Clean up and report

1. Call `t3_preview_close` on any tab you opened in Step 1.
2. When presenting multi-period trends or comparisons, show an inline chart via `html_preview` then `html_render`.
3. Label every metric with its exact UTC date, ISO week, or UTC month, marking the current incomplete period as `(so far)`.
4. Include `app_version` / `channel` context whenever counts reflect local, test, or unreleased builds rather than the live Store release.

**Done when:** Self-opened tabs are closed, DAU/WAU/MAU are reported with exact UTC period labels and version/channel attribution, and multi-period data is charted.

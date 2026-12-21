/**
 * Copyright © Veeam Software Group GmbH.
 */

import { ScheduleFrequency } from '../interfaces';

import type { Report, ReportRun } from '../interfaces';

const FREQUENCY_ORDER: Record<ScheduleFrequency, number> = {
    [ScheduleFrequency.Hourly]: 0,
    [ScheduleFrequency.Daily]: 1,
    [ScheduleFrequency.Weekly]: 2,
    [ScheduleFrequency.Monthly]: 3,
};

const collator = new Intl.Collator(undefined, { sensitivity: 'base', numeric: true });

const toTime = (iso?: string | null): number => (iso ? new Date(iso).getTime() : Number.MAX_SAFE_INTEGER);

/**
 * Ascending comparers for the VSPC Grid's local sorting (it reverses them for descending order).
 * Ties fall back to the report name so the order is stable.
 */
export const byName = (a: Report, b: Report): number => collator.compare(a.name, b.name);

const thenByName = (result: number, a: Report, b: Report): number => result || byName(a, b);

export const reportSorters = {
    name: byName,
    format: (a: Report, b: Report) => thenByName(a.format.localeCompare(b.format), a, b),
    metrics: (a: Report, b: Report) => thenByName(a.metrics.length - b.metrics.length, a, b),
    schedule: (a: Report, b: Report) => thenByName(
        (FREQUENCY_ORDER[a.schedule.frequency] - FREQUENCY_ORDER[b.schedule.frequency]) || a.schedule.time.localeCompare(b.schedule.time),
        a,
        b,
    ),
    state: (a: Report, b: Report) => thenByName(Number(b.schedule.enabled) - Number(a.schedule.enabled), a, b),
    // Reports without a next or last run sort after every dated one.
    nextRun: (a: Report, b: Report) => thenByName(
        toTime(a.schedule.enabled ? a.nextRunUtc : null) - toTime(b.schedule.enabled ? b.nextRunUtc : null),
        a,
        b,
    ),
    lastRun: (a: Report, b: Report) => thenByName(toTime(a.lastRunUtc) - toTime(b.lastRunUtc), a, b),
    createdBy: (a: Report, b: Report) => thenByName(collator.compare(a.createdByName ?? a.createdBy ?? '', b.createdByName ?? b.createdBy ?? ''), a, b),
    modifiedBy: (a: Report, b: Report) => thenByName(collator.compare(a.updatedByName ?? a.updatedBy ?? '', b.updatedByName ?? b.updatedBy ?? ''), a, b),
    lastModified: (a: Report, b: Report) => thenByName(toTime(a.updatedUtc) - toTime(b.updatedUtc), a, b),
};

export const runSorters = {
    started: (a: ReportRun, b: ReportRun) => toTime(a.startedUtc) - toTime(b.startedUtc),
    finished: (a: ReportRun, b: ReportRun) => toTime(a.finishedUtc) - toTime(b.finishedUtc),
    size: (a: ReportRun, b: ReportRun) => (a.fileSizeBytes ?? -1) - (b.fileSizeBytes ?? -1),
};

/** Case-insensitive match of a search term against the report name and description. */
export const matchesSearch = (report: Report, term?: string | null): boolean => {
    const needle = term?.trim().toLowerCase();
    if (!needle) {
        return true;
    }
    return report.name.toLowerCase().includes(needle) || (report.description ?? '').toLowerCase().includes(needle);
};

/**
 * Copyright © Veeam Software Group GmbH.
 */

import type { ReportBuilderLang } from 'configs/languages';

import { ScheduleFrequency } from '../interfaces';

import type { EmailSettings, MetricNode, ReportSchedule } from '../interfaces';

export const TIME_PATTERN = /^([01]\d|2[0-3]):[0-5]\d$/;

export const formatDateTime = (iso?: string | null): string => (iso ? new Date(iso).toLocaleString() : '—');

export const formatSize = (bytes?: number | null): string => {
    if (bytes === null || bytes === undefined) {
        return '—';
    }
    const units = ['B', 'KB', 'MB', 'GB'];
    let value = bytes;
    let unit = 0;
    while (value >= 1024 && unit < units.length - 1) {
        value /= 1024;
        unit++;
    }
    return `${value.toFixed(unit === 0 ? 0 : 1)} ${units[unit]}`;
};

export const describeSchedule = (schedule: ReportSchedule, lang: ReportBuilderLang): string => {
    const zone = schedule.timeZoneId || 'UTC';
    switch (schedule.frequency) {
        case ScheduleFrequency.Hourly:
            return `${lang.HOURLY} :${schedule.time.slice(3)} (${zone})`;
        case ScheduleFrequency.Weekly:
            return `${lang.WEEKLY} ${schedule.daysOfWeek.map(d => d.slice(0, 3)).join(', ')} ${schedule.time} (${zone})`;
        case ScheduleFrequency.Monthly:
            return `${lang.MONTHLY} ${schedule.dayOfMonth} ${schedule.time} (${zone})`;
        default:
            return `${lang.DAILY} ${schedule.time} (${zone})`;
    }
};

export interface MetricLeaf {
    id: string;
    name: string;
    path: string;
    breadcrumb: string[];
    sourceId?: string;
}

/** Flattens the catalog tree into selectable leaves keyed by metric ID. */
export const indexMetrics = (sections: MetricNode[]): Map<string, MetricLeaf> => {
    const result = new Map<string, MetricLeaf>();
    const visit = (node: MetricNode, parents: string[]) => {
        const breadcrumb = [...parents, node.name];
        if (node.children?.length) {
            node.children.forEach(child => visit(child, breadcrumb));
        } else if (node.path) {
            result.set(node.id, { id: node.id, name: node.name, path: node.path, breadcrumb, sourceId: node.source?.metricId });
        }
    };
    sections.forEach(section => visit(section, []));
    return result;
};

export const collectLeafIds = (node: MetricNode): string[] =>
    node.children?.length ? node.children.flatMap(collectLeafIds) : (node.path ? [node.id] : []);

/** Tooltip describing the endpoint and, for parameterized metrics, the chain of endpoints that supply its parameters. */
export const describeMetric = (leaf: MetricLeaf, index: Map<string, MetricLeaf>): string => {
    const lines = [`GET /api/v3${leaf.path}`];
    const visited = new Set<string>([leaf.id]);
    let sourceId = leaf.sourceId;
    while (sourceId && !visited.has(sourceId)) {
        visited.add(sourceId);
        const source = index.get(sourceId);
        if (!source) {
            break;
        }
        lines.push(`  called once per item of: ${source.name} (GET /api/v3${source.path})`);
        sourceId = source.sourceId;
    }
    return lines.join('\n');
};

/**
 * Whether email can be sent with the saved settings: a custom server needs a host and a From address;
 * VSPC's server must be configured in VSPC and readable. Sign-in problems still show up when sending.
 */
export const isSmtpConfigured = (settings: EmailSettings): boolean => (settings.source === 'Custom'
    ? Boolean(settings.custom.host?.trim() && settings.custom.from?.trim())
    : !settings.error && settings.vspcConfigured);

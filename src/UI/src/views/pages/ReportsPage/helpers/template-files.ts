/**
 * Copyright © Veeam Software Group GmbH.
 */

import type { ReportTemplate, TemplateImportItem } from '../interfaces';

/** What an export needs; built-in templates have no last modified date. */
type ExportableTemplate = Pick<ReportTemplate, 'name' | 'description' | 'version' | 'metrics'> & { modifiedUtc?: string | null; };

export const TEMPLATE_FILE_FORMAT = 'ReportBuilder.Templates';
const MAX_NAME_LENGTH = 128;

/** The first "Name (2)", "Name (3)" ... not in use, kept within the name length limit. */
export const uniqueTemplateName = (name: string, isTaken: (name: string) => boolean): string => {
    for (let n = 2; ; n++) {
        const suffix = ` (${n})`;
        const candidate = name.slice(0, MAX_NAME_LENGTH - suffix.length) + suffix;
        if (!isTaken(candidate)) {
            return candidate;
        }
    }
};

/**
 * Exported files hold what a template is (name, description and the ordered metric list), plus its version and
 * when it was last modified (UTC), so whoever imports the file can tell which copy is newer.
 * The top-level version is the file format's; each template's own version is inside its entry.
 */
export const buildTemplateFile = (templates: ExportableTemplate[]): string => JSON.stringify({
    format: TEMPLATE_FILE_FORMAT,
    version: 1,
    templates: templates.map(({ name, description, version, modifiedUtc, metrics }) => ({
        name,
        description: description ?? null,
        version,
        lastModified: modifiedUtc ?? null,
        metrics,
    })),
}, null, 2);

/** A whole number from the file: 3, or the whole-number part of text such as "2.0" (older plugin versions wrote text). */
const toVersion = (value: unknown): number | null => {
    const number = typeof value === 'number' ? value : typeof value === 'string' ? parseInt(value.trim().replace(/^v/i, ''), 10) : NaN;
    return Number.isFinite(number) && number >= 1 ? Math.floor(number) : null;
};

/** An ISO date from the file, or null when it is missing or not a date. */
const toDate = (value: unknown): string | null =>
    (typeof value === 'string' && value.trim() && !Number.isNaN(Date.parse(value)) ? new Date(value).toISOString() : null);

const toInput = (value: unknown): TemplateImportItem | null => {
    if (!value || typeof value !== 'object') {
        return null;
    }
    const { name, description, version, lastModified, modifiedUtc, metrics } = value as Record<string, unknown>;
    if (typeof name !== 'string' || !Array.isArray(metrics)) {
        return null;
    }
    return {
        name,
        description: typeof description === 'string' ? description : null,
        version: toVersion(version),
        lastModified: toDate(lastModified ?? modifiedUtc),
        metrics: metrics.filter((m): m is string => typeof m === 'string'),
    };
};

/**
 * Reads an exported file, a single template object, or a plain array of templates.
 * Throws if the text is not JSON or contains nothing that looks like a template.
 */
export const parseTemplateFile = (text: string): TemplateImportItem[] => {
    const json: unknown = JSON.parse(text);
    const candidates = Array.isArray(json)
        ? json
        : json && typeof json === 'object' && Array.isArray((json as { templates?: unknown; }).templates)
            ? (json as { templates: unknown[]; }).templates
            : [json];
    const templates = candidates.map(toInput).filter((t): t is TemplateImportItem => t !== null);
    if (templates.length === 0) {
        throw new Error('no templates');
    }
    return templates;
};

export const templateFileName = (templates: Pick<ReportTemplate, 'name'>[]): string => {
    const base = templates.length === 1 ? templates[0].name : 'report-templates';
    const safe = base.replace(/[\\/:*?"<>|\s]+/g, '_').replace(/^[_.]+|[_.]+$/g, '') || 'report-template';
    return `${safe}.template.json`;
};

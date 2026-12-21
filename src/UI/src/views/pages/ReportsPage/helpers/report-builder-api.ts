/**
 * Copyright © Veeam Software Group GmbH.
 */

import { useMemo } from 'react';
import { useGlobalServices } from '@veeam-vspc/shared/components';

import type { RequestSuccessResponse } from '@veeam-vspc/shared/vspc/interfaces';

import { getReportBuilderApiUrl } from 'core/helpers';

import type {
    BuiltInTemplate,
    ReportTemplate,
    TemplateImportResult,
    TemplateImportItem,
    TemplateInput,
    GeneralSettings,
    EmailSettings,
    EmailSettingsInput,
    MetricCatalog,
    Organization,
    Report,
    ReportFileContent,
    ReportInput,
    ReportRun,
    TimeZoneOption,
} from '../interfaces';

// Plugin endpoints are absolute (/plugins/{id}/api/v1/...), so the VSPC REST prefix must be skipped.
const options = { skipRestPrefix: true };

// For calls whose errors the plugin shows itself (inline or in its own message box), so VSPC doesn't show a second popup.
// Grid data loads keep VSPC's default error message, because the grid has no error display of its own.
const handledOptions = { skipRestPrefix: true, notShowDefaultError: true };

const unwrap = <T>(promise: Promise<unknown>): Promise<T> =>
    promise.then(response => (response as RequestSuccessResponse<T>).data);

export const useReportBuilderApi = () => {
    const { transportService } = useGlobalServices();

    return useMemo(() => ({
        getMetrics: () => unwrap<MetricCatalog>(transportService.get(getReportBuilderApiUrl('/metrics'), undefined, options)),
        getOrganizations: () => unwrap<Organization[]>(transportService.get(getReportBuilderApiUrl('/organizations'), undefined, options)),
        getTemplates: () => unwrap<ReportTemplate[]>(transportService.get(getReportBuilderApiUrl('/templates'), undefined, options)),
        getBuiltInTemplates: () => unwrap<BuiltInTemplate[]>(transportService.get(getReportBuilderApiUrl('/templates/builtin'), undefined, options)),
        createTemplate: (input: TemplateInput) =>
            unwrap<ReportTemplate>(transportService.post<TemplateInput, unknown>(getReportBuilderApiUrl('/templates'), input, handledOptions)),
        updateTemplate: (id: string, input: TemplateInput) =>
            unwrap<ReportTemplate>(transportService.put<TemplateInput, unknown>(
                getReportBuilderApiUrl(`/templates/${encodeURIComponent(id)}`),
                input,
                handledOptions,
            )),
        importTemplates: (templates: TemplateImportItem[]) =>
            unwrap<TemplateImportResult>(transportService.post<{ templates: TemplateImportItem[]; }, unknown>(
                getReportBuilderApiUrl('/templates/import'),
                { templates },
                handledOptions,
            )),
        deleteTemplate: (id: string) =>
            unwrap<{ id: string; }>(transportService.delete(getReportBuilderApiUrl(`/templates/${encodeURIComponent(id)}`), undefined, handledOptions)),
        getGeneralSettings: () => unwrap<GeneralSettings>(transportService.get(getReportBuilderApiUrl('/settings/general'), undefined, options)),
        saveGeneralSettings: (input: GeneralSettings) =>
            unwrap<GeneralSettings>(transportService.put<GeneralSettings, unknown>(getReportBuilderApiUrl('/settings/general'), input, handledOptions)),
        getEmailSettings: () => unwrap<EmailSettings>(transportService.get(getReportBuilderApiUrl('/settings/email'), undefined, options)),
        saveEmailSettings: (input: EmailSettingsInput) =>
            unwrap<{ saved: boolean; }>(transportService.put<EmailSettingsInput, unknown>(getReportBuilderApiUrl('/settings/email'), input, handledOptions)),
        sendTestEmail: (to: string) =>
            unwrap<{ sent: boolean; }>(transportService.post<{ to: string; }, unknown>(getReportBuilderApiUrl('/settings/email/test'), { to }, handledOptions)),
        // Without recipients the file goes to the report's own recipients.
        sendRun: (id: string, runId: string, recipients?: string[]) =>
            unwrap<ReportRun>(transportService.post<{ recipients?: string[]; }, unknown>(
                getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}/runs/${encodeURIComponent(runId)}/send`),
                recipients ? { recipients } : {},
                handledOptions,
            )),
        getTimeZones: () => unwrap<TimeZoneOption[]>(transportService.get(getReportBuilderApiUrl('/timezones'), undefined, options)),
        getReports: () => unwrap<Report[]>(transportService.get(getReportBuilderApiUrl('/reports'), undefined, options)),
        getReport: (id: string) => unwrap<Report>(transportService.get(getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}`), undefined, handledOptions)),
        createReport: (input: ReportInput) =>
            unwrap<Report>(transportService.post<ReportInput, unknown>(getReportBuilderApiUrl('/reports'), input, handledOptions)),
        updateReport: (id: string, input: ReportInput) =>
            unwrap<Report>(transportService.put<ReportInput, unknown>(getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}`), input, handledOptions)),
        deleteReport: (id: string) =>
            unwrap<{ id: string; }>(transportService.delete(getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}`), undefined, handledOptions)),
        setScheduling: (id: string, enabled: boolean) =>
            unwrap<Report>(transportService.put<{ enabled: boolean; }, unknown>(
                getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}/scheduling`),
                { enabled },
                handledOptions,
            )),
        runReport: (id: string) =>
            unwrap<Report>(transportService.post(getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}/run`), undefined, handledOptions)),
        getRuns: (id: string) =>
            unwrap<ReportRun[]>(transportService.get(getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}/runs`), undefined, options)),
        getRunContent: (id: string, runId: string) =>
            unwrap<ReportFileContent>(transportService.get(
                getReportBuilderApiUrl(`/reports/${encodeURIComponent(id)}/runs/${encodeURIComponent(runId)}/content`),
                undefined,
                handledOptions,
            )),
    }), [transportService]);
};

export type ReportBuilderApi = ReturnType<typeof useReportBuilderApi>;

export const getErrorMessage = (error: unknown): string => {
    const anyError = error as { errors?: { message?: string; }[]; message?: string; } | Array<{ message?: string; }>;
    if (Array.isArray(anyError)) {
        return anyError[0]?.message ?? 'Request failed.';
    }
    return anyError?.errors?.[0]?.message ?? anyError?.message ?? 'Request failed.';
};

export const downloadFile = ({ fileName, contentType, content }: ReportFileContent): void => {
    const blob = new Blob([content], { type: `${contentType};charset=utf-8` });
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = fileName;
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    setTimeout(() => URL.revokeObjectURL(url), 0);
};

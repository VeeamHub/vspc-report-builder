/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useState } from 'react';
import {
    ComboboxKit,
    NumberInputKit,
    PageWizard,
    PortalSpinner,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    StepLayout,
    Text,
    TEXT_VIEW,
    TEXT_WEIGHT,
    TextInputKit,
    useGlobalLang,
    useGlobalServices,
} from '@veeam-vspc/shared/components';

import type { PageWizardStep, WizardStepData } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { EmailStep, isValidEmail } from './EmailStep';
import { ScopeStep } from './ScopeStep';
import { MetricPicker } from '../MetricPicker';
import { ScheduleEditor } from '../ScheduleEditor';
import { describeMetric, describeSchedule, getErrorMessage, indexMetrics, TIME_PATTERN, useReportBuilderApi } from '../../helpers';
import { ReportFormat, ReportScopeMode, ScheduleFrequency } from '../../interfaces';
import { fieldLabelStyle } from '../../styles';

import type { MetricCatalog, Report, ReportInput, TemplateInput, TimeZoneOption } from '../../interfaces';

export interface ReportWizardProps {
    reportId?: string;
    /** Start a new report from a copy of this one. */
    copyFromId?: string;
    /** Start a new report from a template's name, description and metrics. */
    template?: TemplateInput;
    catalog: MetricCatalog;
    timeZones: TimeZoneOption[];
    onClose: () => void;
    /** Called after the report is saved, before the wizard closes. */
    onSaved?: (report: Report) => void;
}

const formats = [
    { value: ReportFormat.Json, text: 'JSON' },
    { value: ReportFormat.Csv, text: 'CSV' },
];

// New reports start unscheduled, in the VSPC server's time zone (UTC if the server's zone isn't in the list).
const createDefaultInput = (timeZones: TimeZoneOption[]): ReportInput => {
    const serverZone = timeZones.find(z => z.isServerTimeZone)?.id ?? 'UTC';
    return {
        name: '',
        description: '',
        format: ReportFormat.Json,
        metrics: [],
        retentionCount: 10,
        schedule: {
            enabled: false,
            frequency: ScheduleFrequency.Daily,
            time: '08:00',
            daysOfWeek: ['Monday'],
            dayOfMonth: 1,
            timeZoneId: serverZone,
        },
        scope: { mode: ReportScopeMode.All, companyUids: [], resellerUids: [] },
        email: { enabled: false, recipients: [], subject: null },
    };
};

/**
 * The wizard keeps one data object for its whole lifetime, so steps write their changes into it
 * and re-render themselves locally.
 */
const useStepInput = ({ data, onDataChange }: WizardStepData<ReportInput>) => {
    const [, rerender] = useState(0);
    return (patch: Partial<ReportInput>) => {
        Object.assign(data, patch);
        onDataChange?.(data);
        rerender(n => n + 1);
    };
};

const Field: React.FC<{ label: string; children: React.ReactNode; }> = ({ label, children }) => (
    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
        <div style={fieldLabelStyle}><Text>{`${label}:`}</Text></div>
        {children}
    </StackView>
);

const NameStep: React.FC<{ step: WizardStepData<ReportInput>; }> = ({ step }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = useStepInput(step);

    return (
        <StepLayout title={lang.STEP_NAME} description={lang.STEP_NAME_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                <Field label={lang.NAME}>
                    <TextInputKit value={step.data.name} onChange={name => update({ name })} maxLength={128} size='420px' />
                </Field>
                <Field label={lang.DESCRIPTION}>
                    <TextInputKit
                        value={step.data.description ?? ''}
                        onChange={description => update({ description })}
                        maxLength={1024}
                        size='420px'
                    />
                </Field>
            </StackView>
        </StepLayout>
    );
};

const MetricsStep: React.FC<{ step: WizardStepData<ReportInput>; catalog: MetricCatalog; }> = ({ step, catalog }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = useStepInput(step);

    return (
        <StepLayout title={lang.STEP_METRICS} description={lang.STEP_METRICS_DESCRIPTION}>
            <div style={{ width: '100%' }}>
                <MetricPicker catalog={catalog} selected={step.data.metrics} onChange={metrics => update({ metrics })} hasError={false} />
            </div>
        </StepLayout>
    );
};

const OutputStep: React.FC<{ step: WizardStepData<ReportInput>; }> = ({ step }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = useStepInput(step);

    return (
        <StepLayout title={lang.STEP_OUTPUT} description={lang.STEP_OUTPUT_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                <Field label={lang.OUTPUT_FORMAT}>
                    <ComboboxKit
                        data={formats}
                        value={step.data.format}
                        valueGetter={option => option.value}
                        textGetter={option => option.text}
                        onChange={format => format && update({ format })}
                        size='200px'
                    />
                </Field>
                <Field label={lang.RETENTION}>
                    <NumberInputKit
                        value={step.data.retentionCount}
                        minValue={1}
                        maxValue={100}
                        onChange={retentionCount => update({ retentionCount: retentionCount ?? 10 })}
                        size='200px'
                    />
                </Field>
            </StackView>
        </StepLayout>
    );
};

const ScheduleStep: React.FC<{ step: WizardStepData<ReportInput>; timeZones: TimeZoneOption[]; }> = ({ step, timeZones }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = useStepInput(step);

    return (
        <StepLayout title={lang.STEP_SCHEDULE} description={lang.STEP_SCHEDULE_DESCRIPTION}>
            <ScheduleEditor schedule={step.data.schedule} timeZones={timeZones} onChange={schedule => update({ schedule })} showErrors />
        </StepLayout>
    );
};

/** "1 company", "3 companies", or nothing for zero. */
const count = (n: number, one: string, many: string): string => (n === 0 ? '' : n === 1 ? one : many.replace('{0}', String(n)));

const ScopeStepContainer: React.FC<{ step: WizardStepData<ReportInput>; }> = ({ step }) => <ScopeStep step={step} update={useStepInput(step)} />;

const EmailStepContainer: React.FC<{ step: WizardStepData<ReportInput>; }> = ({ step }) => <EmailStep step={step} update={useStepInput(step)} />;

const SummaryStep: React.FC<{ step: WizardStepData<ReportInput>; catalog: MetricCatalog; }> = ({ step, catalog }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { data } = step;
    const metricIndex = indexMetrics(catalog.sections);
    const row = (label: string, value: React.ReactNode) => (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.start}>
            <div style={fieldLabelStyle}><Text weight={TEXT_WEIGHT.semiBold}>{`${label}:`}</Text></div>
            <div style={{ minWidth: 0 }}>{value}</div>
        </StackView>
    );

    return (
        <StepLayout title={lang.STEP_SUMMARY} description={lang.STEP_SUMMARY_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                {row(lang.NAME, <Text>{data.name.trim()}</Text>)}
                {data.description?.trim() && row(lang.DESCRIPTION, <Text>{data.description.trim()}</Text>)}
                {row(lang.OUTPUT_FORMAT, <Text>{data.format.toUpperCase()}</Text>)}
                {row(lang.RETENTION, <Text>{lang.REPORTS_KEPT.replace('{0}', String(data.retentionCount))}</Text>)}
                {row(lang.STEP_COMPANIES, <Text>{data.scope.mode === ReportScopeMode.All
                    ? lang.SCOPE_SUMMARY_ALL
                    : lang.SCOPE_SUMMARY_SELECTED.replace('{0}', [
                        count(data.scope.companyUids.length, lang.COMPANY_COUNT_ONE, lang.COMPANY_COUNT),
                        count(data.scope.resellerUids.length, lang.RESELLER_COUNT_ONE, lang.RESELLER_COUNT),
                    ].filter(Boolean).join(', '))}</Text>)}
                {row(lang.SCHEDULE, <Text>{data.schedule.enabled ? describeSchedule(data.schedule, lang) : lang.SCHEDULING_OFF_SUMMARY}</Text>)}
                {row(lang.STEP_EMAIL, <Text>{data.email.enabled && data.email.recipients.length > 0
                    ? lang.EMAIL_SUMMARY_ON.replace('{0}', data.email.recipients.join(', '))
                    : lang.EMAIL_SUMMARY_OFF}</Text>)}
                {row(`${lang.METRICS} (${data.metrics.length})`, (
                    <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
                        {data.metrics.map((id, index) => {
                            const leaf = metricIndex.get(id);
                            if (!leaf) {
                                return <Text key={id} view={TEXT_VIEW.error}>{`${index + 1}. ${id} (unavailable)`}</Text>;
                            }
                            // Same name as the metric picker; the endpoint (and any source chain) stays in the tooltip.
                            return (
                                <span key={id} title={describeMetric(leaf, metricIndex)}>
                                    <Text>{`${index + 1}. ${leaf.breadcrumb.join(' › ')}`}</Text>
                                    <Text view={TEXT_VIEW.secondary}>{`GET /api/v3${leaf.path}`}</Text>
                                </span>
                            );
                        })}
                    </StackView>
                ))}
            </StackView>
        </StepLayout>
    );
};

export const ReportWizard: React.FC<ReportWizardProps> = ({ reportId, copyFromId, template, catalog, timeZones, onClose, onSaved }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();
    const sourceId = reportId ?? copyFromId;
    // A template sets only the name, description and metrics; metrics this VSPC version lacks are left out.
    const [templateMetrics] = useState(() => {
        if (!template) {
            return null;
        }
        const index = indexMetrics(catalog.sections);
        const known = template.metrics.filter(id => index.has(id));
        return { known, missing: template.metrics.length - known.length };
    });
    const [data, setData] = useState<ReportInput | null>(() => {
        if (sourceId) {
            return null;
        }
        const defaults = createDefaultInput(timeZones);
        return template && templateMetrics
            ? { ...defaults, name: template.name.slice(0, 128), description: template.description ?? '', metrics: templateMetrics.known }
            : defaults;
    });

    useEffect(() => {
        if (templateMetrics?.missing) {
            notificationService.warning(lang.NEW_REPORT_WIZARD, lang.TEMPLATE_METRICS_UNAVAILABLE.replace('{0}', String(templateMetrics.missing)));
        }
    }, []);

    useEffect(() => {
        if (!sourceId) {
            return;
        }
        api.getReport(sourceId)
            .then(report => setData({
                name: reportId ? report.name : lang.COPY_OF.replace('{0}', report.name).slice(0, 128),
                description: report.description ?? '',
                format: report.format,
                metrics: [...report.metrics],
                retentionCount: report.retentionCount,
                schedule: { ...report.schedule, daysOfWeek: [...report.schedule.daysOfWeek] },
                scope: {
                    mode: report.scope?.mode ?? ReportScopeMode.All,
                    companyUids: [...(report.scope?.companyUids ?? [])],
                    resellerUids: [...(report.scope?.resellerUids ?? [])],
                },
                email: {
                    enabled: report.email?.enabled ?? false,
                    recipients: [...(report.email?.recipients ?? [])],
                    subject: report.email?.subject ?? null,
                },
            }))
            .catch((e) => {
                notificationService.error(null, getErrorMessage(e));
                onClose();
            });
    }, [api, sourceId]);

    if (!data) {
        return <PortalSpinner />;
    }

    const title = reportId ? lang.EDIT_REPORT_WIZARD : copyFromId ? lang.DUPLICATE_REPORT_WIZARD : lang.NEW_REPORT_WIZARD;

    // VSPC stops Next with a message box that says what is missing.
    const requireThat = (ok: boolean, message: string) => {
        if (!ok) {
            notificationService.warning(title, message);
        }
        return ok;
    };

    const steps: PageWizardStep<ReportInput>[] = [
        {
            id: 'name',
            title: lang.STEP_NAME,
            validate: ({ data: input }) => requireThat(input.name.trim().length > 0, lang.NAME_REQUIRED),
            render: step => <NameStep step={step} />,
        },
        {
            id: 'companies',
            title: lang.STEP_COMPANIES,
            validate: ({ data: { scope } }) => requireThat(
                scope.mode === ReportScopeMode.All || scope.companyUids.length + scope.resellerUids.length > 0,
                lang.SCOPE_REQUIRED,
            ),
            render: step => <ScopeStepContainer step={step} />,
        },
        {
            id: 'metrics',
            title: lang.STEP_METRICS,
            validate: ({ data: input }) => requireThat(input.metrics.length > 0, lang.METRICS_REQUIRED),
            render: step => <MetricsStep step={step} catalog={catalog} />,
        },
        {
            id: 'output',
            title: lang.STEP_OUTPUT,
            render: step => <OutputStep step={step} />,
        },
        {
            id: 'schedule',
            title: lang.STEP_SCHEDULE,
            validate: ({ data: { schedule } }) => requireThat(TIME_PATTERN.test(schedule.time), lang.TIME_INVALID)
                && requireThat(schedule.frequency !== ScheduleFrequency.Weekly || schedule.daysOfWeek.length > 0, lang.DAYS_REQUIRED),
            render: step => <ScheduleStep step={step} timeZones={timeZones} />,
        },
        {
            id: 'email',
            title: lang.STEP_EMAIL,
            validate: ({ data: { email } }) => {
                const invalid = email.recipients.find(r => !isValidEmail(r));
                return requireThat(!invalid, lang.RECIPIENT_INVALID.replace('{0}', invalid ?? ''))
                    && requireThat(!email.enabled || email.recipients.length > 0, lang.RECIPIENTS_REQUIRED);
            },
            render: step => <EmailStepContainer step={step} />,
        },
        {
            id: 'summary',
            title: lang.STEP_SUMMARY,
            render: step => <SummaryStep step={step} catalog={catalog} />,
        },
    ];

    // A rejected promise keeps the wizard open with the user's input.
    const save = ({ data: input }: WizardStepData<ReportInput>) => {
        const payload: ReportInput = {
            ...input,
            name: input.name.trim(),
            description: input.description?.trim() || null,
            email: { ...input.email, subject: input.email.subject?.trim() || null },
        };
        return (reportId ? api.updateReport(reportId, payload) : api.createReport(payload))
            .then((report) => {
                onSaved?.(report);
            })
            .catch((e) => {
                notificationService.error(title, getErrorMessage(e));
                throw e;
            });
    };

    return (
        <PageWizard<ReportInput>
            isEdit={Boolean(reportId)}
            title={reportId ? `${title}: ${data.name}` : title}
            description={lang.WIZARD_DESCRIPTION}
            hasBack
            data={data}
            steps={steps}
            onFinish={save}
            deactivate={onClose}
            doneActionText={lang.FINISH}
            cancelActionText={lang.CANCEL}
            closeMessageText={lang.UNSAVED_CHANGES}
            closeMessageOkButtonText={lang.OK}
            closeMessageCancelButtonText={lang.CANCEL}
        />
    );
};

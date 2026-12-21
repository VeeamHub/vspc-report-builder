/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useState } from 'react';
import {
    PageWizard,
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

import { MetricPicker } from '../ReportsPage/components';
import { describeMetric, getErrorMessage, indexMetrics, useReportBuilderApi } from '../ReportsPage/helpers';
import { fieldLabelStyle } from '../ReportsPage/styles';

import type { MetricCatalog, ReportTemplate, TemplateInput } from '../ReportsPage/interfaces';

export interface TemplateWizardProps {
    template: ReportTemplate;
    catalog: MetricCatalog;
    onClose: () => void;
    onSaved: (template: ReportTemplate) => void;
}

/** Steps write into the wizard's single data object and re-render themselves, as in the report wizard. */
const useStepInput = ({ data, onDataChange }: WizardStepData<TemplateInput>) => {
    const [, rerender] = useState(0);
    return (patch: Partial<TemplateInput>) => {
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

const DetailsStep: React.FC<{ step: WizardStepData<TemplateInput>; }> = ({ step }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = useStepInput(step);

    return (
        <StepLayout title={lang.STEP_TEMPLATE} description={lang.STEP_TEMPLATE_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                <Field label={lang.NAME}>
                    <TextInputKit value={step.data.name} onChange={name => update({ name })} maxLength={128} size='420px' />
                </Field>
                <Field label={lang.DESCRIPTION}>
                    <TextInputKit value={step.data.description ?? ''} onChange={description => update({ description })} maxLength={1024} size='420px' />
                </Field>
            </StackView>
        </StepLayout>
    );
};

const MetricsStep: React.FC<{ step: WizardStepData<TemplateInput>; catalog: MetricCatalog; }> = ({ step, catalog }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = useStepInput(step);

    return (
        <StepLayout title={lang.STEP_METRICS} description={lang.STEP_TEMPLATE_METRICS_DESCRIPTION}>
            <div style={{ width: '100%' }}>
                <MetricPicker catalog={catalog} selected={step.data.metrics} onChange={metrics => update({ metrics })} hasError={false} />
            </div>
        </StepLayout>
    );
};

const SummaryStep: React.FC<{ step: WizardStepData<TemplateInput>; catalog: MetricCatalog; version: number; }> = ({ step, catalog, version }) => {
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
        <StepLayout title={lang.STEP_SUMMARY} description={lang.STEP_TEMPLATE_SUMMARY_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
                {row(lang.NAME, <Text>{data.name.trim()}</Text>)}
                {data.description?.trim() && row(lang.DESCRIPTION, <Text>{data.description.trim()}</Text>)}
                {row(lang.VERSION, <Text>{lang.VERSION_AFTER_SAVE.replace('{0}', String(version + 1)).replace('{1}', String(version))}</Text>)}
                {row(`${lang.METRICS} (${data.metrics.length})`, (
                    <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
                        {data.metrics.map((id, index) => {
                            const leaf = metricIndex.get(id);
                            return leaf
                                ? <span key={id} title={describeMetric(leaf, metricIndex)}><Text>{`${index + 1}. ${leaf.breadcrumb.join(' › ')}`}</Text></span>
                                : <Text key={id} view={TEXT_VIEW.error}>{`${index + 1}. ${id} (unavailable)`}</Text>;
                        })}
                    </StackView>
                ))}
            </StackView>
        </StepLayout>
    );
};

/** Edits a template's name, description and metrics; saving raises its version by one. */
export const TemplateWizard: React.FC<TemplateWizardProps> = ({ template, catalog, onClose, onSaved }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();
    // Metrics this VSPC version doesn't offer can't be saved, so they are left out up front, with a warning.
    const [initial] = useState(() => {
        const index = indexMetrics(catalog.sections);
        const metrics = template.metrics.filter(id => index.has(id));
        return {
            data: { name: template.name, description: template.description ?? '', metrics },
            missing: template.metrics.length - metrics.length,
        };
    });
    const [warned, setWarned] = useState(false);
    if (initial.missing > 0 && !warned) {
        setWarned(true);
        notificationService.warning(lang.EDIT_TEMPLATE, lang.TEMPLATE_METRICS_UNAVAILABLE.replace('{0}', String(initial.missing)));
    }

    const requireThat = (ok: boolean, message: string) => {
        if (!ok) {
            notificationService.warning(lang.EDIT_TEMPLATE, message);
        }
        return ok;
    };

    const steps: PageWizardStep<TemplateInput>[] = [
        {
            id: 'template',
            title: lang.STEP_TEMPLATE,
            validate: ({ data }) => requireThat(data.name.trim().length > 0, lang.TEMPLATE_NAME_REQUIRED),
            render: step => <DetailsStep step={step} />,
        },
        {
            id: 'metrics',
            title: lang.STEP_METRICS,
            validate: ({ data }) => requireThat(data.metrics.length > 0, lang.METRICS_REQUIRED),
            render: step => <MetricsStep step={step} catalog={catalog} />,
        },
        {
            id: 'summary',
            title: lang.STEP_SUMMARY,
            render: step => <SummaryStep step={step} catalog={catalog} version={template.version} />,
        },
    ];

    // A rejected promise keeps the wizard open, so a taken name can be changed.
    const save = ({ data }: WizardStepData<TemplateInput>) => api.updateTemplate(template.id, {
        name: data.name.trim(),
        description: data.description?.trim() || null,
        metrics: data.metrics,
    })
        .then((saved) => {
            onSaved(saved);
        })
        .catch((e) => {
            notificationService.error(lang.EDIT_TEMPLATE, getErrorMessage(e));
            throw e;
        });

    return (
        <PageWizard<TemplateInput>
            isEdit
            title={`${lang.EDIT_TEMPLATE}: ${template.name}`}
            description={lang.TEMPLATE_WIZARD_DESCRIPTION}
            hasBack
            data={initial.data}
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

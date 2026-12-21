/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useState } from 'react';
import {
    ACTION_VIEW,
    DIALOG_SIZE,
    RadiobuttonKit,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_VIEW,
    TextInputKit,
    useGlobalLang,
    useGlobalServices,
    VspcDialog,
} from '@veeam-vspc/shared/components';

import type { ReportBuilderLang } from 'configs/languages';

import { getErrorMessage, uniqueTemplateName, useReportBuilderApi } from '../../helpers';
import { fieldLabelStyle } from '../../styles';

import type { Report, ReportTemplate } from '../../interfaces';

export interface SaveTemplateDialogProps {
    report: Report;
    deactivate: () => void;
}

const sameName = (a: string, b: string) => a.trim().toLowerCase() === b.trim().toLowerCase();
const indent: React.CSSProperties = { paddingLeft: 24 };

/**
 * Saves a report's name, description and ordered metrics as a template. When a template already has the name,
 * the dialog asks whether to update that template (its version goes up by one) or create a new one.
 */
export const SaveTemplateDialog: React.FC<SaveTemplateDialogProps> = ({ report, deactivate }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();
    const [name, setName] = useState(report.name);
    const [description, setDescription] = useState(report.description ?? '');
    // Set once the name turns out to be taken; the dialog then asks what to do.
    const [existing, setExisting] = useState<ReportTemplate | null>(null);
    const [choice, setChoice] = useState<'update' | 'new'>('update');
    const [newName, setNewName] = useState('');
    const [templates, setTemplates] = useState<ReportTemplate[]>([]);
    const [error, setError] = useState<string | null>(null);
    const [saving, setSaving] = useState(false);

    const content = (templateName: string) => ({ name: templateName, description: description.trim() || null, metrics: report.metrics });

    const run = (action: () => Promise<void>) => {
        setSaving(true);
        setError(null);
        action()
            // Shown in the dialog so the user can change their choice and save again.
            .catch(e => setError(getErrorMessage(e)))
            .finally(() => setSaving(false));
    };

    const create = (templateName: string) => api.createTemplate(content(templateName)).then((template) => {
        deactivate();
        notificationService.success(lang.SAVE_AS_TEMPLATE, lang.TEMPLATE_SAVED.replace('{0}', template.name));
    });

    const save = () => {
        if (!existing) {
            const trimmed = name.trim();
            if (!trimmed) {
                setError(lang.TEMPLATE_NAME_REQUIRED);
                return;
            }
            run(async () => {
                const all = await api.getTemplates();
                const match = all.find(t => sameName(t.name, trimmed));
                if (!match) {
                    await create(trimmed);
                    return;
                }
                setTemplates(all);
                setExisting(match);
                setChoice('update');
                setNewName(uniqueTemplateName(trimmed, candidate => all.some(t => sameName(t.name, candidate))));
            });
            return;
        }

        if (choice === 'update') {
            run(() => api.updateTemplate(existing.id, content(existing.name)).then((template) => {
                deactivate();
                notificationService.success(
                    lang.SAVE_AS_TEMPLATE,
                    lang.TEMPLATE_UPDATED_VERSION.replace('{0}', template.name).replace('{1}', String(template.version)),
                );
            }));
            return;
        }

        const trimmed = newName.trim();
        if (!trimmed) {
            setError(lang.TEMPLATE_NAME_REQUIRED);
            return;
        }
        if (templates.some(t => sameName(t.name, trimmed))) {
            setError(lang.IMPORT_NAME_TAKEN.replace('{0}', trimmed));
            return;
        }
        // The service still refuses a name taken in the meantime; that shows here as an error.
        run(() => create(trimmed));
    };

    const field = (label: string, control: React.ReactNode) => (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
            <div style={{ ...fieldLabelStyle, minWidth: 110 }}><Text>{`${label}:`}</Text></div>
            {control}
        </StackView>
    );

    const details = (
        <>
            <Text view={TEXT_VIEW.secondary}>{lang.SAVE_AS_TEMPLATE_DESCRIPTION}</Text>
            {field(lang.NAME, <TextInputKit value={name} onChange={setName} maxLength={128} size='360px' error={!!error && !name.trim()} />)}
            {field(lang.DESCRIPTION, <TextInputKit value={description} onChange={setDescription} maxLength={1024} size='360px' />)}
            {field(lang.METRICS, <Text>{String(report.metrics.length)}</Text>)}
        </>
    );

    const conflict = existing && (
        <>
            <Text>{lang.SAVE_TEMPLATE_EXISTS.replace('{0}', existing.name).replace('{1}', String(existing.version))}</Text>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                <RadiobuttonKit
                    name='save-template-choice'
                    value='update'
                    checked={choice === 'update'}
                    onChange={() => { setChoice('update'); setError(null); }}
                >
                    {lang.SAVE_TEMPLATE_UPDATE}
                </RadiobuttonKit>
                <div style={indent}>
                    <Text view={TEXT_VIEW.secondary}>{lang.SAVE_TEMPLATE_UPDATE_HINT.replace('{0}', String(existing.version + 1))}</Text>
                </div>
            </StackView>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                <RadiobuttonKit
                    name='save-template-choice'
                    value='new'
                    checked={choice === 'new'}
                    onChange={() => setChoice('new')}
                >
                    {lang.SAVE_TEMPLATE_NEW}
                </RadiobuttonKit>
                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center} style={indent}>
                    <Text>{`${lang.NAME}:`}</Text>
                    <TextInputKit
                        value={newName}
                        onChange={(value) => { setNewName(value); setChoice('new'); setError(null); }}
                        maxLength={128}
                        size='320px'
                        error={!!error && choice === 'new'}
                    />
                </StackView>
            </StackView>
        </>
    );

    return (
        <VspcDialog
            header={existing ? lang.IMPORT_CONFLICT_TITLE : lang.SAVE_AS_TEMPLATE}
            title={report.name}
            onRequestClose={deactivate}
            loading={saving}
            actions={[
                { text: lang.SAVE, onClick: save, disabled: saving },
                { text: lang.CANCEL, onClick: deactivate, view: ACTION_VIEW.secondary },
            ]}
            size={{ width: DIALOG_SIZE.m, height: DIALOG_SIZE.auto }}
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                {existing ? conflict : details}
                {error && <Text view={TEXT_VIEW.error}>{error}</Text>}
            </StackView>
        </VspcDialog>
    );
};

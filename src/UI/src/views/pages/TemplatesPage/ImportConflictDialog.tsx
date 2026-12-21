/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useState } from 'react';
import {
    ACTION_VIEW,
    CheckboxKit,
    DIALOG_SIZE,
    RadiobuttonKit,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_VIEW,
    TEXT_WEIGHT,
    TextInputKit,
    useGlobalLang,
    VspcDialog,
} from '@veeam-vspc/shared/components';

import type { ReportBuilderLang } from 'configs/languages';

import { formatDateTime } from '../ReportsPage/helpers';

import type { TemplateImportItem } from '../ReportsPage/interfaces';

/** What the user chose for one imported template whose name is taken. */
export type ImportConflictChoice =
    | { action: 'overwrite'; applyToAll: boolean; }
    | { action: 'rename'; name: string; applyToAll: boolean; }
    | { action: 'skip'; }
    | { action: 'cancel'; };

export interface ImportConflict {
    incoming: TemplateImportItem;
    /** The template that has the name: an existing one, or an earlier template in the same file. */
    existing: TemplateImportItem & { modifiedUtc?: string | null; };
    existingIsInFile: boolean;
    /** A free name to offer for "Import with a different name". */
    suggestedName: string;
    /** Conflicts still to come after this one, for "Do the same for the others". */
    remaining: number;
    isNameTaken: (name: string) => boolean;
    resolve: (choice: ImportConflictChoice) => void;
}

export interface ImportConflictDialogProps {
    conflict: ImportConflict;
    deactivate: () => void;
}

const indent: React.CSSProperties = { paddingLeft: 24 };
const compareGrid: React.CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'max-content max-content max-content 1fr',
    columnGap: 24,
    rowGap: 4,
    alignItems: 'baseline',
};

export const ImportConflictDialog: React.FC<ImportConflictDialogProps> = ({ conflict, deactivate }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { incoming, existing, existingIsInFile, suggestedName, remaining, isNameTaken, resolve } = conflict;
    const [action, setAction] = useState<'overwrite' | 'rename'>('overwrite');
    const [name, setName] = useState(suggestedName);
    const [applyToAll, setApplyToAll] = useState(false);
    const [error, setError] = useState<string | null>(null);

    const finish = (choice: ImportConflictChoice) => {
        deactivate();
        resolve(choice);
    };

    const confirm = () => {
        if (action === 'overwrite') {
            finish({ action: 'overwrite', applyToAll });
            return;
        }
        const trimmed = name.trim();
        if (!trimmed) {
            setError(lang.TEMPLATE_NAME_REQUIRED);
            return;
        }
        if (isNameTaken(trimmed)) {
            setError(lang.IMPORT_NAME_TAKEN.replace('{0}', trimmed));
            return;
        }
        finish({ action: 'rename', name: trimmed, applyToAll });
    };

    // An existing template has modifiedUtc; an earlier template in the same file has the file's lastModified.
    const existingModified = existing.modifiedUtc ?? existing.lastModified ?? null;
    const incomingModified = incoming.lastModified ?? null;
    const newer = existingModified && incomingModified ? Date.parse(incomingModified) - Date.parse(existingModified) : null;
    const comparison = newer === null
        ? null
        : newer > 0 ? lang.IMPORT_CONFLICT_FILE_NEWER : newer < 0 ? lang.IMPORT_CONFLICT_EXISTING_NEWER : lang.IMPORT_CONFLICT_SAME_TIME;

    const cell = (content: React.ReactNode, header = false) => (
        <Text weight={header ? TEXT_WEIGHT.semiBold : undefined}>{content}</Text>
    );
    const version = (template: TemplateImportItem) => (template.version ? String(template.version) : '—');
    const date = (iso: string | null) => (iso ? formatDateTime(iso) : '—');

    return (
        <VspcDialog
            header={lang.IMPORT_CONFLICT_TITLE}
            title={incoming.name}
            onRequestClose={() => finish({ action: 'cancel' })}
            actions={[
                { text: lang.IMPORT, onClick: confirm },
                { text: lang.SKIP, onClick: () => finish({ action: 'skip' }), view: ACTION_VIEW.secondary },
                { text: lang.CANCEL, onClick: () => finish({ action: 'cancel' }), view: ACTION_VIEW.secondary },
            ]}
            size={{ width: DIALOG_SIZE.m, height: DIALOG_SIZE.auto }}
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                <Text>{(existingIsInFile ? lang.IMPORT_CONFLICT_IN_FILE : lang.IMPORT_CONFLICT_MESSAGE).replace('{0}', existing.name)}</Text>
                <div style={compareGrid}>
                    {cell('', true)}
                    {cell(lang.VERSION, true)}
                    {cell(lang.METRICS, true)}
                    {cell(lang.LAST_MODIFIED, true)}
                    {cell(`${lang.IMPORT_CONFLICT_EXISTING}:`, true)}
                    {cell(version(existing))}
                    {cell(String(existing.metrics.length))}
                    {cell(date(existingModified))}
                    {cell(`${lang.IMPORT_CONFLICT_FROM_FILE}:`, true)}
                    {cell(version(incoming))}
                    {cell(String(incoming.metrics.length))}
                    {cell(date(incomingModified))}
                </div>
                {comparison && <Text view={TEXT_VIEW.secondary}>{comparison}</Text>}

                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                    <RadiobuttonKit
                        name='import-conflict'
                        value='overwrite'
                        checked={action === 'overwrite'}
                        onChange={() => { setAction('overwrite'); setError(null); }}
                    >
                        {lang.IMPORT_OVERWRITE}
                    </RadiobuttonKit>
                    <div style={indent}>
                        <Text view={TEXT_VIEW.secondary}>
                            {!existingIsInFile && existing.version
                                // Same rule as the service: the file's version or the existing one plus one, whichever is higher.
                                ? lang.IMPORT_OVERWRITE_HINT_VERSION.replace('{0}', String(Math.max(existing.version + 1, incoming.version ?? 1)))
                                : lang.IMPORT_OVERWRITE_HINT}
                        </Text>
                    </div>
                </StackView>

                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                    <RadiobuttonKit
                        name='import-conflict'
                        value='rename'
                        checked={action === 'rename'}
                        onChange={() => setAction('rename')}
                    >
                        {lang.IMPORT_RENAME}
                    </RadiobuttonKit>
                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center} style={indent}>
                        <Text>{`${lang.NAME}:`}</Text>
                        <TextInputKit
                            value={name}
                            onChange={(value) => { setName(value); setAction('rename'); setError(null); }}
                            maxLength={128}
                            size='320px'
                            error={!!error}
                        />
                    </StackView>
                </StackView>

                {remaining > 0 && (
                    <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                        <CheckboxKit checked={applyToAll} onChange={setApplyToAll}>
                            {lang.IMPORT_APPLY_TO_ALL.replace('{0}', String(remaining))}
                        </CheckboxKit>
                        {applyToAll && action === 'rename' && (
                            <div style={indent}>
                                <Text view={TEXT_VIEW.secondary}>{lang.IMPORT_APPLY_TO_ALL_HINT.replace('{0}', `${incoming.name} (2)`)}</Text>
                            </div>
                        )}
                    </StackView>
                )}

                {error && <Text view={TEXT_VIEW.error}>{error}</Text>}
            </StackView>
        </VspcDialog>
    );
};

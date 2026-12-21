/**
 * Copyright © Veeam Software Group GmbH.
 */

import { uniqueTemplateName } from '../ReportsPage/helpers';

import type { ImportConflict, ImportConflictChoice } from './ImportConflictDialog';
import type { ReportTemplate, TemplateImportItem } from '../ReportsPage/interfaces';

const MAX_NAME_LENGTH = 128;
const key = (name: string) => name.trim().toLowerCase();

type Holder = TemplateImportItem & { modifiedUtc?: string | null; };

/**
 * Works out what to send for an import. A template whose name is in use (by an existing template, or an earlier
 * template in the same file) is passed to ask, which says whether to overwrite, rename, skip or stop.
 * Returns null when the user stops the import.
 */
export const planImport = async (
    items: TemplateImportItem[],
    existing: ReportTemplate[],
    ask: (conflict: Omit<ImportConflict, 'resolve'>) => Promise<ImportConflictChoice>,
): Promise<TemplateImportItem[] | null> => {
    const taken = new Map<string, { holder: Holder; inFile: boolean; }>(existing.map(t => [key(t.name), { holder: t, inFile: false }]));
    const isTaken = (name: string) => taken.has(key(name));

    // Which items clash, counted up front so the dialog can offer "Do the same for the other N".
    const seen = new Set(taken.keys());
    const clashes = items.map((item) => {
        const k = key(item.name.slice(0, MAX_NAME_LENGTH));
        const clash = k.length > 0 && seen.has(k);
        seen.add(k);
        return clash;
    });

    const plan: TemplateImportItem[] = [];
    let forAll: 'overwrite' | 'rename' | null = null;

    for (let i = 0; i < items.length; i++) {
        const item = items[i];
        const name = item.name.trim().slice(0, MAX_NAME_LENGTH);
        const hit = name ? taken.get(key(name)) : undefined;
        if (!hit) {
            // A nameless template is sent as is, so the service reports it as not imported.
            plan.push({ ...item, name });
            if (name) {
                taken.set(key(name), { holder: item, inFile: true });
            }
            continue;
        }

        const suggestedName = uniqueTemplateName(name, isTaken);
        let choice: ImportConflictChoice;
        if (forAll === 'overwrite') {
            choice = { action: 'overwrite', applyToAll: true };
        } else if (forAll === 'rename') {
            choice = { action: 'rename', name: suggestedName, applyToAll: true };
        } else {
            choice = await ask({
                incoming: { ...item, name },
                existing: hit.holder,
                existingIsInFile: hit.inFile,
                suggestedName,
                remaining: clashes.slice(i + 1).filter(Boolean).length,
                isNameTaken: isTaken,
            });
        }

        if (choice.action === 'cancel') {
            return null;
        }
        if (choice.action === 'skip') {
            continue;
        }
        if (choice.applyToAll) {
            forAll = choice.action;
        }
        if (choice.action === 'overwrite') {
            plan.push({ ...item, name, overwrite: true });
            taken.set(key(name), { holder: item, inFile: true });
        } else {
            plan.push({ ...item, name: choice.name });
            taken.set(key(choice.name), { holder: { ...item, name: choice.name }, inFile: true });
        }
    }

    return plan;
};

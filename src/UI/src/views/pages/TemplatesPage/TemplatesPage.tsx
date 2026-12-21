/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useMemo, useRef, useState } from 'react';
import {
    Grid,
    GridSortDirections,
    MODAL_VIEW,
    PortalSpinner,
    Search,
    SortingMode,
    StackView,
    STACK_DIRECTION,
    Text,
    TEXT_VIEW,
    Toolbar,
    TOOLBAR_ITEM_TYPE,
    toolbarItemDecorators,
    useGlobalLang,
    useGlobalServices,
    useGridApi,
    useModal,
} from '@veeam-vspc/shared/components';
import { useFullPage } from '@veeam-vspc/shared/generic/hooks';
import { TabBar } from '@veeam/components';
import { Add, ArrowDownload, ArrowImport, Delete, Edit } from '@veeam-vspc/shared/icons';

import type { GridColumnProps, ToolbarItem } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { BuiltInTemplateList } from './BuiltInTemplateList';
import { ImportConflictDialog } from './ImportConflictDialog';
import { planImport } from './import-plan';
import { TemplateWizard } from './TemplateWizard';
import { ReportWizard } from '../ReportsPage/components';
import {
    buildTemplateFile,
    downloadFile,
    formatDateTime,
    getErrorMessage,
    indexMetrics,
    parseTemplateFile,
    templateFileName,
    uniqueTemplateName,
    useReportBuilderApi,
} from '../ReportsPage/helpers';
import { singleLineCellStyle } from '../ReportsPage/styles';

import type { ImportConflict, ImportConflictChoice } from './ImportConflictDialog';
import type { BuiltInTemplate, MetricCatalog, ReportTemplate, TemplateImportItem, TemplateImportResult, TemplateInput, TimeZoneOption } from '../ReportsPage/interfaces';

const pageStyle: React.CSSProperties = { padding: '0 16px 16px', height: '100%', boxSizing: 'border-box' };
const tabbedPageStyle: React.CSSProperties = { ...pageStyle, display: 'flex', flexDirection: 'column', gap: 8 };
const gridAreaStyle: React.CSSProperties = { flex: 1, minHeight: 0 };
const MAX_IMPORT_BYTES = 1024 * 1024;
const compareText = (a?: string | null, b?: string | null) => (a ?? '').localeCompare(b ?? '', undefined, { sensitivity: 'base', numeric: true });

interface TemplateFilter {
    search?: string;
}

interface ActionToolbarProps {
    onNewReport: (template: ReportTemplate) => void;
    onEdit: (template: ReportTemplate) => void;
    onImport: () => void;
    onExport: (templates: ReportTemplate[]) => void;
    onDelete: (templates: ReportTemplate[]) => Promise<unknown>;
}

const FilterToolbar: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    return <Toolbar items={[{ type: TOOLBAR_ITEM_TYPE.customControl, render: () => <Search name={'search'} placeholder={lang.SEARCH_TEMPLATE} /> }]} />;
};

const ActionToolbar: React.FC<ActionToolbarProps> = ({ onNewReport, onEdit, onImport, onExport, onDelete }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const gridApi = useGridApi<ReportTemplate, unknown, TemplateFilter>();
    const selected = () => (gridApi?.selected ?? []) as ReportTemplate[];
    const single = toolbarItemDecorators.disallowWithoutSingleSelection();
    const some = toolbarItemDecorators.disallowWithoutSelection();

    const items: ToolbarItem[] = [
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Add />, text: lang.NEW_REPORT_FROM_TEMPLATE, decorators: [single], onClick: () => onNewReport(selected()[0]) },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Edit />, text: lang.EDIT, decorators: [single], onClick: () => onEdit(selected()[0]) },
        { type: TOOLBAR_ITEM_TYPE.separator },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <ArrowImport />, text: lang.IMPORT, onClick: onImport },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <ArrowDownload />, text: lang.EXPORT, decorators: [some], onClick: () => onExport(selected()) },
        { type: TOOLBAR_ITEM_TYPE.separator },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <Delete />,
            text: lang.DELETE,
            decorators: [some],
            onClick: () => { onDelete(selected()).finally(() => gridApi?.reloadGrid(false)); },
        },
    ];
    return <Toolbar items={items} />;
};

export const TemplatesPage: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();
    const fileInput = useRef<HTMLInputElement>(null);
    const [catalog, setCatalog] = useState<MetricCatalog | null>(null);
    const [timeZones, setTimeZones] = useState<TimeZoneOption[]>([]);
    const [error, setError] = useState<string | null>(null);
    // Changing the key remounts the grid so it reloads after an import or edit.
    const [gridKey, setGridKey] = useState(0);
    const reloadGrid = () => setGridKey(key => key + 1);
    const [tab, setTab] = useState<'mine' | 'builtIn'>('mine');

    useEffect(() => {
        Promise.all([api.getMetrics(), api.getTimeZones()])
            .then(([metricCatalog, zones]) => {
                setCatalog(metricCatalog);
                setTimeZones(zones);
            })
            .catch(e => setError(getErrorMessage(e)));
    }, [api]);

    const metricIndex = useMemo(() => (catalog ? indexMetrics(catalog.sections) : new Map()), [catalog]);

    const [reportWizard, reportWizardActions] = useFullPage<TemplateInput>({
        view: MODAL_VIEW.pageWithAppBar,
        render: ({ data: template, deactivate }) => (catalog && template
            ? (
                <ReportWizard
                    template={template}
                    catalog={catalog}
                    timeZones={timeZones}
                    onClose={deactivate}
                    onSaved={report => notificationService.success(lang.NEW_REPORT_FROM_TEMPLATE, lang.REPORT_CREATED_FROM_TEMPLATE.replace('{0}', report.name))}
                />
            )
            : null),
    });

    const [editWizard, editWizardActions] = useFullPage<ReportTemplate>({
        view: MODAL_VIEW.pageWithAppBar,
        render: ({ data: template, deactivate }) => (catalog && template
            ? (
                <TemplateWizard
                    template={template}
                    catalog={catalog}
                    onClose={deactivate}
                    onSaved={(saved) => {
                        reloadGrid();
                        notificationService.success(lang.EDIT_TEMPLATE, lang.TEMPLATE_UPDATED.replace('{0}', saved.name).replace('{1}', String(saved.version)));
                    }}
                />
            )
            : null),
    });

    const [conflictDialog, conflictDialogActions] = useModal<ImportConflict>({
        render: ({ data: conflict, deactivate }) => (conflict ? <ImportConflictDialog conflict={conflict} deactivate={deactivate} /> : <></>),
    });
    const askAboutConflict = (conflict: Omit<ImportConflict, 'resolve'>) =>
        new Promise<ImportConflictChoice>(resolve => conflictDialogActions.activate({ ...conflict, resolve }));

    const columns = useMemo<GridColumnProps<ReportTemplate>[]>(() => [
        { id: 'name', title: lang.NAME, cell: t => t.name, sorterFn: (a, b) => compareText(a.name, b.name), minWidth: 200 },
        // Set by the service: 1 for a new template, one higher after each change.
        { id: 'version', title: lang.VERSION, cell: t => String(t.version), sorterFn: (a, b) => a.version - b.version, width: 100 },
        { id: 'description', title: lang.DESCRIPTION, cell: t => t.description, defaultValue: '—', isSortable: false, minWidth: 220 },
        {
            id: 'metrics',
            title: lang.METRICS,
            // The metrics in their report order; the tooltip shows the full list.
            cell: (t) => {
                const names = t.metrics.map((id, i) => `${i + 1}. ${metricIndex.get(id)?.breadcrumb.join(' › ') ?? `${id} (unavailable)`}`);
                return <span style={singleLineCellStyle} title={names.join('\n')}>{`${t.metrics.length}: ${names.join(', ')}`}</span>;
            },
            sorterFn: (a, b) => a.metrics.length - b.metrics.length,
            hidden: true,
            minWidth: 320,
        },
        {
            id: 'modifiedBy',
            title: lang.MODIFIED_BY,
            // Templates saved before 1.0.17 recorded no user.
            cell: (t) => {
                const user = t.modifiedByName ?? t.modifiedBy;
                return user ? <span style={singleLineCellStyle} title={user}>{user}</span> : null;
            },
            defaultValue: '—',
            sorterFn: (a, b) => compareText(a.modifiedByName ?? a.modifiedBy, b.modifiedByName ?? b.modifiedBy),
            minWidth: 160,
        },
        {
            id: 'lastModified',
            title: lang.LAST_MODIFIED,
            cell: t => (t.modifiedUtc ? formatDateTime(t.modifiedUtc) : null),
            defaultValue: '—',
            sorterFn: (a, b) => (a.modifiedUtc ? Date.parse(a.modifiedUtc) : 0) - (b.modifiedUtc ? Date.parse(b.modifiedUtc) : 0),
            minWidth: 170,
        },
    ], [lang, metricIndex]);

    const exportTemplates = (templates: Parameters<typeof buildTemplateFile>[0]) => downloadFile({
        fileName: templateFileName(templates),
        contentType: 'application/json',
        content: buildTemplateFile(templates),
    });

    // A built-in template can't be changed, so it is copied into My Templates (as version 1) to be edited there.
    const copyBuiltIn = async (template: BuiltInTemplate) => {
        try {
            const mine = await api.getTemplates();
            const isTaken = (name: string) => mine.some(t => t.name.trim().toLowerCase() === name.trim().toLowerCase());
            const name = isTaken(template.name) ? uniqueTemplateName(template.name, isTaken) : template.name;
            const copy = await api.createTemplate({ name, description: template.description ?? null, metrics: template.metrics });
            reloadGrid();
            notificationService.success(lang.COPY_TO_MY_TEMPLATES, lang.BUILT_IN_COPIED.replace('{0}', template.name).replace('{1}', copy.name));
        } catch (e) {
            notificationService.error(lang.COPY_TO_MY_TEMPLATES, getErrorMessage(e));
        }
    };

    const deleteTemplates = (templates: ReportTemplate[]) => {
        const question = templates.length === 1
            ? `${lang.DELETE_TEMPLATE_CONFIRM}\n\n${templates[0].name}`
            : `${lang.DELETE_TEMPLATES_CONFIRM}\n\n${templates.map(t => t.name).join('\n')}`;
        return notificationService.confirm(lang.DELETE_TEMPLATE, question)
            .then(button => (String(button) === 'Yes'
                ? templates.reduce<Promise<unknown>>((chain, t) => chain.then(() => api.deleteTemplate(t.id)), Promise.resolve())
                : undefined))
            .catch(e => notificationService.error(lang.DELETE_TEMPLATE, getErrorMessage(e)));
    };

    const describeImport = (result: TemplateImportResult): string => {
        const count = result.imported.length;
        const lines = [lang.IMPORT_DONE.replace('{0}', count === 1 ? lang.TEMPLATE_COUNT_ONE : lang.TEMPLATE_COUNT.replace('{0}', String(count)))];
        result.imported.forEach(({ template, requestedName, overwritten, skippedMetrics }) => {
            if (overwritten) {
                lines.push(lang.IMPORT_OVERWRITTEN.replace('{0}', template.name));
            } else if (requestedName !== template.name) {
                // Only when a template with the chosen name appeared after the user was asked.
                lines.push(lang.IMPORT_RENAMED.replace('{0}', requestedName).replace('{1}', template.name));
            }
            if (skippedMetrics.length > 0) {
                lines.push(lang.IMPORT_SKIPPED_METRICS.replace('{0}', template.name).replace('{1}', String(skippedMetrics.length)));
            }
        });
        result.rejected.forEach(r => lines.push(lang.IMPORT_REJECTED.replace('{0}', r.name ? `"${r.name}"` : lang.TEMPLATE).replace('{1}', r.message)));
        return lines.join('\n');
    };

    const importFile = async (file: File) => {
        if (file.size > MAX_IMPORT_BYTES) {
            notificationService.warning(lang.IMPORT_TEMPLATES, lang.IMPORT_FILE_TOO_LARGE);
            return;
        }
        let templates: TemplateImportItem[];
        try {
            templates = parseTemplateFile(await file.text());
        } catch {
            notificationService.warning(lang.IMPORT_TEMPLATES, lang.IMPORT_INVALID_FILE);
            return;
        }
        try {
            const plan = await planImport(templates, await api.getTemplates(), askAboutConflict);
            if (!plan) {
                return;
            }
            if (plan.length === 0) {
                notificationService.info(lang.IMPORT_TEMPLATES, lang.IMPORT_NOTHING_SELECTED);
                return;
            }
            // The file's dates are only for the conflict window; the service records the import time.
            const result = await api.importTemplates(plan.map(item => ({ ...item, lastModified: undefined })));
            reloadGrid();
            const message = describeImport(result);
            if (result.imported.length === 0) {
                notificationService.warning(lang.IMPORT_TEMPLATES, message);
            } else {
                notificationService.success(lang.IMPORT_TEMPLATES, message);
            }
        } catch (e) {
            notificationService.error(lang.IMPORT_TEMPLATES, getErrorMessage(e));
        }
    };

    if (error) {
        return <StackView direction={STACK_DIRECTION.column} style={pageStyle}><Text view={TEXT_VIEW.error}>{error}</Text></StackView>;
    }
    if (!catalog) {
        return <PortalSpinner />;
    }

    const myTemplates = (
            <Grid<ReportTemplate, unknown, TemplateFilter>
                key={gridKey}
                // A new state ID whenever default columns change, so a layout saved by an earlier version doesn't hide them.
                stateId={'ReportBuilder.Templates.v3'}
                style={{ height: '100%' }}
                columns={columns}
                data={({ filter }) => api.getTemplates().then((templates) => {
                    const term = filter?.search?.trim().toLowerCase();
                    const rows = term
                        ? templates.filter(t => t.name.toLowerCase().includes(term) || (t.description ?? '').toLowerCase().includes(term))
                        : templates;
                    return { data: rows, meta: { pagingInfo: { total: rows.length, count: rows.length, offset: 0 } } };
                })}
                sortingMode={SortingMode.Local}
                initialState={{ sort: { key: 'name', direction: GridSortDirections.Asc } }}
                selection={{ field: 'id', checkbox: true, multiple: true }}
                disablePagination
                disableAutoUpdate
                toggleable
                resizable
                texts={{ empty: lang.NO_TEMPLATES }}
                toolbars={[
                    () => <FilterToolbar />,
                    () => (
                        <ActionToolbar
                            onNewReport={({ name, description, metrics }) => reportWizardActions.activate({ name, description, metrics })}
                            onEdit={template => editWizardActions.activate(template)}
                            onImport={() => fileInput.current?.click()}
                            onExport={exportTemplates}
                            onDelete={deleteTemplates}
                        />
                    ),
                ]}
            />
    );

    return (
        <div style={tabbedPageStyle}>
            <TabBar
                items={[
                    { title: lang.MY_TEMPLATES, active: tab === 'mine', onClick: () => setTab('mine') },
                    { title: lang.BUILT_IN_TEMPLATES, active: tab === 'builtIn', onClick: () => setTab('builtIn') },
                ]}
            />
            <div style={gridAreaStyle}>
                {tab === 'mine'
                    ? myTemplates
                    : (
                        <BuiltInTemplateList
                            metricIndex={metricIndex}
                            onNewReport={({ name, description, metrics }) => reportWizardActions.activate({ name, description, metrics })}
                            onCopy={copyBuiltIn}
                            onExport={exportTemplates}
                        />
                    )}
            </div>
            <input
                ref={fileInput}
                type='file'
                accept='.json,application/json'
                style={{ display: 'none' }}
                onChange={(event) => {
                    const file = event.target.files?.[0];
                    // Reset so choosing the same file again still triggers a change.
                    event.target.value = '';
                    if (file) {
                        importFile(file);
                    }
                }}
            />
            {reportWizard}
            {editWizard}
            {conflictDialog}
        </div>
    );
};

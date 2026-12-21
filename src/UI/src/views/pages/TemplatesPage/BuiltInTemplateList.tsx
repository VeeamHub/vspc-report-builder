/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useMemo } from 'react';
import {
    Grid,
    GridSortDirections,
    Search,
    SortingMode,
    Toolbar,
    TOOLBAR_ITEM_TYPE,
    toolbarItemDecorators,
    useGlobalLang,
    useGridApi,
} from '@veeam-vspc/shared/components';
import { Add, ArrowDownload, DocumentCopy } from '@veeam-vspc/shared/icons';

import type { GridColumnProps, ToolbarItem } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { useReportBuilderApi } from '../ReportsPage/helpers';
import { singleLineCellStyle } from '../ReportsPage/styles';

import type { MetricLeaf } from '../ReportsPage/helpers';
import type { BuiltInTemplate } from '../ReportsPage/interfaces';

interface BuiltInFilter {
    search?: string;
}

export interface BuiltInTemplateListProps {
    metricIndex: Map<string, MetricLeaf>;
    onNewReport: (template: BuiltInTemplate) => void;
    onCopy: (template: BuiltInTemplate) => void;
    onExport: (templates: BuiltInTemplate[]) => void;
}

const compareText = (a?: string | null, b?: string | null) => (a ?? '').localeCompare(b ?? '', undefined, { sensitivity: 'base', numeric: true });

const FilterToolbar: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    return <Toolbar items={[{ type: TOOLBAR_ITEM_TYPE.customControl, render: () => <Search name={'search'} placeholder={lang.SEARCH_TEMPLATE} /> }]} />;
};

// No edit or delete: built-in templates are read-only. Copy makes an editable template under My Templates.
const ActionToolbar: React.FC<Omit<BuiltInTemplateListProps, 'metricIndex'>> = ({ onNewReport, onCopy, onExport }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const gridApi = useGridApi<BuiltInTemplate, unknown, BuiltInFilter>();
    const selected = () => (gridApi?.selected ?? []) as BuiltInTemplate[];
    const single = toolbarItemDecorators.disallowWithoutSingleSelection();
    const some = toolbarItemDecorators.disallowWithoutSelection();

    const items: ToolbarItem[] = [
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Add />, text: lang.NEW_REPORT_FROM_TEMPLATE, decorators: [single], onClick: () => onNewReport(selected()[0]) },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <DocumentCopy />, text: lang.COPY_TO_MY_TEMPLATES, decorators: [single], onClick: () => onCopy(selected()[0]) },
        { type: TOOLBAR_ITEM_TYPE.separator },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <ArrowDownload />, text: lang.EXPORT, decorators: [some], onClick: () => onExport(selected()) },
    ];
    return <Toolbar items={items} />;
};

/** The read-only templates that ship with the plugin. */
export const BuiltInTemplateList: React.FC<BuiltInTemplateListProps> = ({ metricIndex, ...actions }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const api = useReportBuilderApi();

    const columns = useMemo<GridColumnProps<BuiltInTemplate>[]>(() => [
        { id: 'name', title: lang.NAME, cell: t => t.name, sorterFn: (a, b) => compareText(a.name, b.name), minWidth: 220 },
        { id: 'category', title: lang.CATEGORY, cell: t => t.category, sorterFn: (a, b) => compareText(a.category, b.category) || compareText(a.name, b.name), minWidth: 180 },
        { id: 'version', title: lang.VERSION, cell: t => String(t.version), sorterFn: (a, b) => a.version - b.version, width: 100 },
        {
            id: 'description',
            title: lang.DESCRIPTION,
            cell: t => <span style={singleLineCellStyle} title={t.description ?? ''}>{t.description}</span>,
            defaultValue: '—',
            isSortable: false,
            minWidth: 320,
        },
        {
            id: 'metrics',
            title: lang.METRICS,
            cell: (t) => {
                const names = t.metrics.map((id, i) => `${i + 1}. ${metricIndex.get(id)?.breadcrumb.join(' › ') ?? id}`);
                return <span style={singleLineCellStyle} title={names.join('\n')}>{`${t.metrics.length}: ${names.join(', ')}`}</span>;
            },
            sorterFn: (a, b) => a.metrics.length - b.metrics.length,
            hidden: true,
            minWidth: 320,
        },
    ], [lang, metricIndex]);

    return (
        <Grid<BuiltInTemplate, unknown, BuiltInFilter>
            stateId={'ReportBuilder.BuiltInTemplates'}
            style={{ height: '100%' }}
            columns={columns}
            data={({ filter }) => api.getBuiltInTemplates().then((templates) => {
                const term = filter?.search?.trim().toLowerCase();
                const rows = term
                    ? templates.filter(t => [t.name, t.category, t.description ?? ''].some(text => text.toLowerCase().includes(term)))
                    : templates;
                return { data: rows, meta: { pagingInfo: { total: rows.length, count: rows.length, offset: 0 } } };
            })}
            sortingMode={SortingMode.Local}
            initialState={{ sort: { key: 'category', direction: GridSortDirections.Asc } }}
            selection={{ field: 'id', checkbox: true, multiple: true }}
            disablePagination
            disableAutoUpdate
            toggleable
            resizable
            texts={{ empty: lang.NO_BUILT_IN_TEMPLATES }}
            toolbars={[
                () => <FilterToolbar />,
                () => <ActionToolbar {...actions} />,
            ]}
        />
    );
};

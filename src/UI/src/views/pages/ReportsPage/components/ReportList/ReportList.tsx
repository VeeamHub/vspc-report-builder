/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useMemo } from 'react';
import {
    Grid,
    GridSortDirections,
    LinkButton,
    Search,
    SortingMode,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    StatusIcon,
    Toolbar,
    TOOLBAR_ITEM_TYPE,
    toolbarItemDecorators,
    useGlobalLang,
    useGridApi,
} from '@veeam-vspc/shared/components';
import {
    Add,
    ArrowDownload,
    CheckmarkCircle,
    Delete,
    DocumentCopy,
    DocumentMultiple,
    DocumentTextClock,
    Edit,
    ICON_SIZES,
    PlayStart,
    Prohibited,
} from '@veeam-vspc/shared/icons';

import type { GridColumnProps, ToolbarItem, ToolbarPayload } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { describeRunStatus, describeSchedule, formatDateTime, matchesSearch, reportSorters, useReportBuilderApi } from '../../helpers';

import { singleLineCellStyle } from '../../styles';

import type { Report } from '../../interfaces';

export interface ReportListFilter {
    search?: string;
}

export interface ReportListProps {
    onCreate: () => void;
    onEdit: (report: Report) => void;
    onDuplicate: (report: Report) => void;
    onSaveAsTemplate: (report: Report) => void;
    onHistory: (report: Report) => void;
    /** Opens the details window of the report's latest run. */
    onLastRunDetails: (report: Report) => void;
    onRun: (reports: Report[]) => Promise<unknown>;
    onDownloadLatest: (report: Report) => Promise<unknown>;
    onDelete: (reports: Report[]) => Promise<unknown>;
    onSetScheduling: (reports: Report[], enabled: boolean) => Promise<unknown>;
}

const selectedReports = (payload: ToolbarPayload): Report[] => (payload.selectedItems ?? []) as unknown as Report[];

/** Disables a toolbar item unless the selected reports satisfy the predicate. */
const allowWhen = (predicate: (reports: Report[]) => boolean) =>
    (payload: ToolbarPayload) => ({ disabled: !predicate(selectedReports(payload)) });

const FilterToolbar: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();

    return (
        <Toolbar
            items={[
                {
                    type: TOOLBAR_ITEM_TYPE.customControl,
                    render: () => <Search name={'search'} placeholder={lang.SEARCH_REPORT} />,
                },
            ]}
        />
    );
};

const ActionToolbar: React.FC<ReportListProps> = ({ onCreate, onEdit, onDuplicate, onSaveAsTemplate, onHistory, onRun, onDownloadLatest, onDelete, onSetScheduling }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const gridApi = useGridApi<Report, unknown, ReportListFilter>();
    const selected = () => (gridApi?.selected ?? []) as Report[];
    // Refresh rows after an action; keep the selection unless rows were removed.
    const refresh = (preserveSelection = true) => gridApi?.reloadGrid(preserveSelection);

    const single = toolbarItemDecorators.disallowWithoutSingleSelection();
    const some = toolbarItemDecorators.disallowWithoutSelection();
    const noneRunning = allowWhen(reports => reports.every(r => !r.isRunning));

    const items: ToolbarItem[] = [
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Add />, text: lang.NEW, onClick: onCreate },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <Edit />, text: lang.EDIT, decorators: [single], onClick: () => onEdit(selected()[0]) },
        { type: TOOLBAR_ITEM_TYPE.button, iconSrc: <DocumentCopy />, text: lang.DUPLICATE, decorators: [single], onClick: () => onDuplicate(selected()[0]) },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <DocumentMultiple />,
            text: lang.SAVE_AS_TEMPLATE,
            decorators: [single],
            onClick: () => onSaveAsTemplate(selected()[0]),
        },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <Delete />,
            text: lang.DELETE,
            decorators: [some, noneRunning],
            onClick: () => { onDelete(selected()).finally(() => refresh(false)); },
        },
        { type: TOOLBAR_ITEM_TYPE.separator },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <PlayStart />,
            text: lang.RUN_NOW,
            decorators: [some, noneRunning],
            onClick: () => { onRun(selected()).finally(() => refresh()); },
        },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <ArrowDownload />,
            text: lang.DOWNLOAD_LATEST,
            decorators: [single, allowWhen(reports => !!reports[0]?.lastRunUtc)],
            onClick: () => { onDownloadLatest(selected()[0]); },
        },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <DocumentTextClock />,
            text: lang.HISTORY,
            decorators: [single],
            onClick: () => onHistory(selected()[0]),
        },
        { type: TOOLBAR_ITEM_TYPE.separator },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <CheckmarkCircle />,
            text: lang.ENABLE,
            decorators: [some, allowWhen(reports => reports.some(r => !r.schedule.enabled))],
            onClick: () => { onSetScheduling(selected().filter(r => !r.schedule.enabled), true).finally(() => refresh()); },
        },
        {
            type: TOOLBAR_ITEM_TYPE.button,
            iconSrc: <Prohibited />,
            text: lang.DISABLE,
            decorators: [some, allowWhen(reports => reports.some(r => r.schedule.enabled))],
            onClick: () => { onSetScheduling(selected().filter(r => r.schedule.enabled), false).finally(() => refresh()); },
        },
    ];

    return <Toolbar items={items} />;
};

export const ReportList: React.FC<ReportListProps> = (props) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const api = useReportBuilderApi();

    const userCell = (user: string | null | undefined) => {
        const label = user || lang.UNKNOWN_USER;
        return <span style={singleLineCellStyle} title={label}>{label}</span>;
    };

    const columns = useMemo<GridColumnProps<Report>[]>(() => [
        { id: 'name', title: lang.NAME, cell: r => r.name, sorterFn: reportSorters.name, minWidth: 160 },
        { id: 'description', title: lang.DESCRIPTION, cell: r => r.description, defaultValue: '—', isSortable: false, hidden: true },
        { id: 'format', title: lang.FORMAT, cell: r => r.format.toUpperCase(), sorterFn: reportSorters.format, width: 90 },
        { id: 'metrics', title: lang.METRICS, cell: r => r.metrics.length, sorterFn: reportSorters.metrics, width: 90, hidden: true },
        { id: 'schedule', title: lang.SCHEDULE, cell: r => describeSchedule(r.schedule, lang), sorterFn: reportSorters.schedule, minWidth: 150 },
        {
            id: 'state',
            title: lang.STATE,
            cell: r => (r.schedule.enabled ? lang.ENABLED : lang.DISABLED),
            sorterFn: reportSorters.state,
            width: 110,
        },
        {
            id: 'nextRun',
            title: lang.NEXT_RUN,
            cell: r => (r.schedule.enabled && r.nextRunUtc ? formatDateTime(r.nextRunUtc) : null),
            defaultValue: '—',
            sorterFn: reportSorters.nextRun,
            minWidth: 160,
        },
        {
            id: 'lastRun',
            title: lang.LAST_RUN,
            cell: (r) => {
                if (!r.isRunning && !r.lastRunStatus) {
                    return lang.NEVER;
                }
                const { status, text } = describeRunStatus(r.isRunning ? 'Running' : r.lastRunStatus!, lang);
                const label = r.isRunning ? lang.GENERATING : `${text} · ${formatDateTime(r.lastRunUtc)}`;
                return (
                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center} style={{ minWidth: 0 }}>
                        <StatusIcon status={status} size={ICON_SIZES.m} />
                        {/* A run in progress has no details yet. */}
                        {r.isRunning
                            ? <span style={singleLineCellStyle} title={label}>{label}</span>
                            : <LinkButton truncate tooltip={label} onClick={() => props.onLastRunDetails(r)}>{label}</LinkButton>}
                    </StackView>
                );
            },
            sorterFn: reportSorters.lastRun,
            minWidth: 240,
        },
        // Hidden by default like Description; shown from the column menu.
        {
            id: 'createdBy',
            title: lang.CREATED_BY,
            cell: r => userCell(r.createdByName ?? r.createdBy),
            sorterFn: reportSorters.createdBy,
            hidden: true,
            minWidth: 160,
        },
        {
            id: 'modifiedBy',
            title: lang.MODIFIED_BY,
            cell: r => userCell(r.updatedByName ?? r.updatedBy),
            sorterFn: reportSorters.modifiedBy,
            hidden: true,
            minWidth: 160,
        },
        {
            id: 'lastModified',
            title: lang.LAST_MODIFIED,
            cell: r => formatDateTime(r.updatedUtc),
            sorterFn: reportSorters.lastModified,
            hidden: true,
            minWidth: 170,
        },
    ], [lang, props.onLastRunDetails]);

    return (
        <Grid<Report, unknown, ReportListFilter>
            stateId={'ReportBuilder.Reports'}
            style={{ height: '100%' }}
            columns={columns}
            data={({ filter }) => api.getReports().then((reports) => {
                const matching = reports.filter(r => matchesSearch(r, filter?.search));
                return { data: matching, meta: { pagingInfo: { total: matching.length, count: matching.length, offset: 0 } } };
            })}
            sortingMode={SortingMode.Local}
            initialState={{ sort: { key: 'name', direction: GridSortDirections.Asc } }}
            selection={{ field: 'id', checkbox: true, multiple: true }}
            disablePagination
            // Picks up status changes from scheduled and running generations.
            autoUpdateInterval={10_000}
            toggleable
            resizable
            defaultColumnMinWidth={90}
            texts={{ empty: lang.NO_REPORTS }}
            toolbars={[
                () => <FilterToolbar />,
                () => <ActionToolbar {...props} />,
            ]}
        />
    );
};

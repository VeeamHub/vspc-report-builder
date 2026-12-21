/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useMemo, useState } from 'react';
import {
    Button,
    BUTTON_VIEW,
    Grid,
    GridSortDirections,
    LinkButton,
    SortingMode,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    StatusIcon,
    Text,
    TEXT_SIZE,
    TEXT_WEIGHT,
    Toolbar,
    TOOLBAR_ITEM_TYPE,
    toolbarItemDecorators,
    useGlobalLang,
    useGlobalServices,
    useGridApi,
    useModal,
} from '@veeam-vspc/shared/components';
import { ArrowDownload, ArrowLeft, ICON_SIZES, MailArrowForward } from '@veeam-vspc/shared/icons';

import type { GridColumnProps, ToolbarPayload } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { describeRunStatus, downloadFile, formatDateTime, formatSize, getErrorMessage, isSmtpConfigured, runSorters, useReportBuilderApi } from '../../helpers';

import { RunDetailsDialog } from './RunDetailsDialog';
import { SendRunDialog } from './SendRunDialog';

import type { Report, ReportRun } from '../../interfaces';

export interface RunHistoryProps {
    report: Report;
    onBack: () => void;
}

interface RunToolbarProps {
    report: Report;
    /** Null while the email settings are loading or could not be read; Send is then left enabled and the service decides. */
    smtpConfigured: boolean | null;
    onSend: (run: ReportRun) => void;
}

const RunToolbar: React.FC<RunToolbarProps> = ({ report, smtpConfigured, onSend }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const api = useReportBuilderApi();
    const { notificationService } = useGlobalServices();
    const gridApi = useGridApi<ReportRun, unknown, unknown>();

    const gridSelected = () => (gridApi?.selected ?? [])[0] as ReportRun | undefined;

    const send = () => {
        const run = gridSelected();
        if (run) {
            onSend(run);
        }
    };

    const download = () => {
        const run = (gridApi?.selected ?? [])[0] as ReportRun | undefined;
        if (run) {
            api.getRunContent(report.id, run.id)
                .then(downloadFile)
                .catch(e => notificationService.error(null, getErrorMessage(e)));
        }
    };

    return (
        <Toolbar
            items={[
                {
                    type: TOOLBAR_ITEM_TYPE.button,
                    iconSrc: <ArrowDownload />,
                    text: lang.DOWNLOAD,
                    decorators: [
                        toolbarItemDecorators.disallowWithoutSingleSelection(),
                        (payload: ToolbarPayload) => ({ disabled: !(payload.selectedItems?.[0] as unknown as ReportRun | undefined)?.fileName }),
                    ],
                    onClick: download,
                },
                {
                    type: TOOLBAR_ITEM_TYPE.button,
                    iconSrc: <MailArrowForward />,
                    text: lang.SEND,
                    decorators: [
                        toolbarItemDecorators.disallowWithoutSingleSelection(),
                        // Recipients are chosen when sending, so only a missing file or SMTP server stops it.
                        (payload: ToolbarPayload) => ({
                            disabled: !(payload.selectedItems?.[0] as unknown as ReportRun | undefined)?.fileName || smtpConfigured === false,
                        }),
                    ],
                    onClick: send,
                },
            ]}
        />
    );
};

export const RunHistory: React.FC<RunHistoryProps> = ({ report, onBack }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const api = useReportBuilderApi();
    const [detailsDialog, detailsActions] = useModal<ReportRun>({
        render: ({ data: run, deactivate }) => (run ? <RunDetailsDialog report={report} run={run} deactivate={deactivate} /> : <></>),
    });
    // Changing the key remounts the grid so it shows who a run was just sent to.
    const [gridKey, setGridKey] = useState(0);
    const [sendDialog, sendActions] = useModal<ReportRun>({
        render: ({ data: run, deactivate }) => (run
            ? <SendRunDialog report={report} run={run} deactivate={deactivate} onSent={() => setGridKey(key => key + 1)} />
            : <></>),
    });
    const [smtpConfigured, setSmtpConfigured] = useState<boolean | null>(null);

    useEffect(() => {
        api.getEmailSettings()
            .then(settings => setSmtpConfigured(isSmtpConfigured(settings)))
            .catch(() => setSmtpConfigured(null));
    }, [api]);

    const columns = useMemo<GridColumnProps<ReportRun>[]>(() => [
        { id: 'started', title: lang.STARTED, cell: run => formatDateTime(run.startedUtc), sorterFn: runSorters.started, minWidth: 170 },
        { id: 'finished', title: lang.FINISHED, cell: run => (run.finishedUtc ? formatDateTime(run.finishedUtc) : null), defaultValue: '—', sorterFn: runSorters.finished, minWidth: 170 },
        { id: 'trigger', title: lang.TRIGGER, cell: run => run.trigger, width: 110 },
        {
            id: 'status',
            title: lang.STATUS,
            cell: (run) => {
                const { status, text } = describeRunStatus(run.status, lang);
                return (
                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
                        <StatusIcon status={status} size={ICON_SIZES.m} />
                        <Text>{text}</Text>
                    </StackView>
                );
            },
            width: 130,
        },
        { id: 'format', title: lang.FORMAT, cell: run => run.format.toUpperCase(), width: 90 },
        {
            id: 'emailed',
            title: lang.EMAILED,
            cell: run => (run.emailedUtc
                ? <span title={run.emailedTo.join(', ')}>{formatDateTime(run.emailedUtc)}</span>
                : null),
            defaultValue: '—',
            minWidth: 160,
        },
        { id: 'size', title: lang.SIZE, cell: run => (run.fileSizeBytes ? formatSize(run.fileSizeBytes) : null), defaultValue: '—', sorterFn: runSorters.size, width: 100 },
        {
            id: 'details',
            title: lang.DETAILS,
            // Opens the run details window; the first message is the link text, all messages are in the tooltip.
            cell: run => (
                <LinkButton
                    truncate
                    tooltip={run.messages.length > 0 ? run.messages.join('\n') : lang.VIEW_DETAILS}
                    onClick={() => detailsActions.activate(run)}
                >
                    {run.messages.length === 0
                        ? lang.VIEW_DETAILS
                        : run.messages.length > 1 ? `${run.messages[0]} (+${run.messages.length - 1})` : run.messages[0]}
                </LinkButton>
            ),
            isSortable: false,
            minWidth: 300,
        },
    ], [lang, detailsActions]);

    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ height: '100%' }}>
            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                <Button ui={BUTTON_VIEW.secondary} iconBefore={<ArrowLeft />} onClick={onBack}>{lang.BACK_TO_REPORTS}</Button>
                <Text size={TEXT_SIZE.l} weight={TEXT_WEIGHT.semiBold}>{`${lang.RUN_HISTORY}: ${report.name}`}</Text>
            </StackView>

            <div style={{ flex: 1, minHeight: 0 }}>
                <Grid<ReportRun, unknown, unknown>
                    key={gridKey}
                    columns={columns}
                    style={{ height: '100%' }}
                    data={() => api.getRuns(report.id).then(runs => ({
                        data: runs,
                        meta: { pagingInfo: { total: runs.length, count: runs.length, offset: 0 } },
                    }))}
                    sortingMode={SortingMode.Local}
                    initialState={{ sort: { key: 'started', direction: GridSortDirections.Desc } }}
                    selection={{ field: 'id', checkbox: false, multiple: false }}
                    disablePagination
                    autoUpdateInterval={10_000}
                    resizable
                    texts={{ empty: lang.NO_RUNS }}
                    toolbars={[() => <RunToolbar report={report} smtpConfigured={smtpConfigured} onSend={run => sendActions.activate(run)} />]}
                />
            </div>
            {detailsDialog}
            {sendDialog}
        </StackView>
    );
};

/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';
import {
    ACTION_VIEW,
    DIALOG_SIZE,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    StatusIcon,
    STATUSES,
    Text,
    TEXT_VIEW,
    TEXT_WEIGHT,
    useGlobalLang,
    VspcDialog,
} from '@veeam-vspc/shared/components';
import { ICON_SIZES } from '@veeam-vspc/shared/icons';

import type { ReportBuilderLang } from 'configs/languages';

import { describeRunStatus, formatDateTime, formatSize } from '../../helpers';
import { cellStyle, fieldLabelStyle, headerCellStyle, panelStyle, tableStyle } from '../../styles';

import type { Report, ReportRun, RunLogEntry, RunLogLevel } from '../../interfaces';

export interface RunDetailsDialogProps {
    report: Report;
    run: ReportRun;
    deactivate: () => void;
}

const levelStatus: Record<RunLogLevel, STATUSES> = {
    Error: STATUSES.error,
    Warning: STATUSES.warning,
    Information: STATUSES.info,
    Debug: STATUSES.neutral,
};

const formatDuration = (from: string, to?: string | null): string | null => {
    if (!to) {
        return null;
    }
    const seconds = Math.max(0, (new Date(to).getTime() - new Date(from).getTime()) / 1000);
    return seconds < 60 ? `${seconds.toFixed(1)} s` : `${Math.floor(seconds / 60)} min ${Math.round(seconds % 60)} s`;
};

// Shows the time with seconds, which matters when several entries land in the same minute.
const formatTime = (iso: string): string => new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });

export const RunDetailsDialog: React.FC<RunDetailsDialogProps> = ({ report, run, deactivate }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const levelLabel: Record<RunLogLevel, string> = {
        Error: lang.LEVEL_ERROR,
        Warning: lang.LEVEL_WARNING,
        Information: lang.LEVEL_INFORMATION,
        Debug: lang.LEVEL_DEBUG,
    };

    // Runs from before run logs existed only kept their warnings and errors.
    const legacy = !run.log?.length && !run.logLevel;
    const entries: RunLogEntry[] = legacy
        ? run.messages.map(message => ({ timeUtc: run.finishedUtc ?? run.startedUtc, level: 'Warning', message }))
        : run.log ?? [];

    const { status, text } = describeRunStatus(run.status, lang);
    const row = (label: string, value: React.ReactNode) => (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
            <div style={fieldLabelStyle}><Text weight={TEXT_WEIGHT.semiBold}>{`${label}:`}</Text></div>
            <div style={{ minWidth: 0 }}>{value}</div>
        </StackView>
    );

    return (
        <VspcDialog
            header={lang.RUN_DETAILS}
            title={`${report.name} · ${formatDateTime(run.startedUtc)}`}
            onRequestClose={deactivate}
            actions={[{ text: lang.CLOSE, onClick: deactivate, view: ACTION_VIEW.secondary }]}
            size={{ width: '960px', height: DIALOG_SIZE.auto }}
            limitDimensions
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.l} style={{ width: '100%' }}>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                    {row(lang.STATUS, (
                        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
                            <StatusIcon status={status} size={ICON_SIZES.m} />
                            <Text>{text}</Text>
                        </StackView>
                    ))}
                    {row(lang.TRIGGER, <Text>{run.trigger}</Text>)}
                    {row(lang.STARTED, <Text>{formatDateTime(run.startedUtc)}</Text>)}
                    {row(lang.FINISHED, <Text>{formatDateTime(run.finishedUtc)}</Text>)}
                    {row(lang.DURATION, <Text>{formatDuration(run.startedUtc, run.finishedUtc) ?? '—'}</Text>)}
                    {row(lang.FORMAT, <Text>{run.fileName ? `${run.fileName} (${formatSize(run.fileSizeBytes)})` : run.format.toUpperCase()}</Text>)}
                    {row(lang.EMAILED, <Text>{run.emailedUtc ? `${formatDateTime(run.emailedUtc)} · ${run.emailedTo.join(', ')}` : lang.NOT_EMAILED}</Text>)}
                    {run.logLevel && row(lang.LOG_LEVEL, <Text>{levelLabel[run.logLevel]}</Text>)}
                </StackView>

                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s} style={{ width: '100%' }}>
                    <Text weight={TEXT_WEIGHT.semiBold}>{`${lang.LOG} (${entries.length})`}</Text>
                    {legacy && <Text view={TEXT_VIEW.secondary}>{lang.LOG_LEGACY}</Text>}
                    {entries.length === 0
                        ? <Text view={TEXT_VIEW.secondary}>{lang.LOG_EMPTY}</Text>
                        : (
                            // The dialog body scrolls, so the log is not given a scroll area of its own.
                            <div style={{ ...panelStyle, padding: 0, overflow: 'visible' }}>
                                <table style={tableStyle}>
                                    <thead>
                                        <tr>
                                            <th style={{ ...headerCellStyle, width: 90 }}>{lang.LOG_TIME}</th>
                                            <th style={{ ...headerCellStyle, width: 130 }}>{lang.LEVEL}</th>
                                            <th style={headerCellStyle}>{lang.MESSAGE}</th>
                                        </tr>
                                    </thead>
                                    <tbody>
                                        {entries.map((entry, index) => (
                                            <tr key={index}>
                                                <td style={{ ...cellStyle, whiteSpace: 'nowrap' }}>{formatTime(entry.timeUtc)}</td>
                                                <td style={cellStyle}>
                                                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
                                                        <StatusIcon status={levelStatus[entry.level]} size={ICON_SIZES.s} />
                                                        <Text>{levelLabel[entry.level]}</Text>
                                                    </StackView>
                                                </td>
                                                <td style={{ ...cellStyle, wordBreak: 'break-word' }}><Text>{entry.message}</Text></td>
                                            </tr>
                                        ))}
                                    </tbody>
                                </table>
                            </div>
                        )}
                </StackView>
            </StackView>
        </VspcDialog>
    );
};

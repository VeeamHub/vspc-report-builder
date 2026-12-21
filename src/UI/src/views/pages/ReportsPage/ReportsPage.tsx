/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useState } from 'react';
import {
    MODAL_VIEW,
    PortalSpinner,
    StackView,
    STACK_DIRECTION,
    Text,
    TEXT_VIEW,
    useGlobalLang,
    useGlobalServices,
    useModal,
} from '@veeam-vspc/shared/components';
import { useFullPage } from '@veeam-vspc/shared/generic/hooks';

import type { ReportBuilderLang } from 'configs/languages';

import { ReportList, ReportWizard, RunDetailsDialog, RunHistory, SaveTemplateDialog } from './components';
import { downloadFile, getErrorMessage, useReportBuilderApi } from './helpers';

import type { MetricCatalog, Report, ReportRun, TimeZoneOption } from './interfaces';

type View =
    | { mode: 'list'; }
    | { mode: 'history'; report: Report; };

interface WizardTarget {
    reportId?: string;
    copyFromId?: string;
}

// Same gutter as the content of VSPC's own pages.
const pageStyle: React.CSSProperties = { padding: '0 16px 16px', height: '100%', boxSizing: 'border-box' };

export const ReportsPage: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();

    const [view, setView] = useState<View>({ mode: 'list' });
    const [catalog, setCatalog] = useState<MetricCatalog | null>(null);
    const [timeZones, setTimeZones] = useState<TimeZoneOption[]>([]);
    const [error, setError] = useState<string | null>(null);
    // Changing the key remounts the grid so it reloads after the wizard closes.
    const [listKey, setListKey] = useState(0);

    // Opens like VSPC's own configuration wizards: a full page below the app bar.
    const [wizard, wizardActions] = useFullPage<WizardTarget>({
        view: MODAL_VIEW.pageWithAppBar,
        render: ({ data: target, deactivate }) => (catalog
            ? (
                <ReportWizard
                    reportId={target?.reportId}
                    copyFromId={target?.copyFromId}
                    catalog={catalog}
                    timeZones={timeZones}
                    onClose={() => {
                        deactivate();
                        setListKey(key => key + 1);
                    }}
                />
            )
            : null),
    });

    useEffect(() => {
        Promise.all([api.getMetrics(), api.getTimeZones()])
            .then(([metricCatalog, zones]) => {
                setCatalog(metricCatalog);
                setTimeZones(zones);
            })
            .catch(e => setError(getErrorMessage(e)));
    }, [api]);

    const [templateDialog, templateDialogActions] = useModal<Report>({
        render: ({ data: report, deactivate }) => (report ? <SaveTemplateDialog report={report} deactivate={deactivate} /> : <></>),
    });

    const handleError = (e: unknown) => notificationService.error(null, getErrorMessage(e));

    const [runDetails, runDetailsActions] = useModal<{ report: Report; run: ReportRun; }>({
        render: ({ data, deactivate }) => (data ? <RunDetailsDialog report={data.report} run={data.run} deactivate={deactivate} /> : <></>),
    });

    // Runs come back newest first, so the first one is the run shown in the Last Run column.
    const openLastRunDetails = (report: Report) => api.getRuns(report.id)
        .then((runs) => {
            if (runs.length === 0) {
                return notificationService.info(null, lang.NO_RUN_DETAILS);
            }
            runDetailsActions.activate({ report, run: runs[0] });
        })
        .catch(handleError);

    // Runs each request in turn and reports the first failure; the grid reloads afterwards either way.
    const forEach = (reports: Report[], action: (report: Report) => Promise<unknown>) =>
        reports.reduce<Promise<unknown>>((chain, report) => chain.then(() => action(report)), Promise.resolve())
            .catch(handleError);

    // Runs come back newest first; the latest report is the newest run that produced a file.
    const downloadLatest = (report: Report) => api.getRuns(report.id)
        .then(async (runs) => {
            const latest = runs.find(run => run.fileName);
            if (!latest) {
                await notificationService.info(null, lang.NO_GENERATED_REPORT);
                return;
            }
            downloadFile(await api.getRunContent(report.id, latest.id));
        })
        .catch(handleError);

    const deleteReports = (reports: Report[]) => {
        const question = reports.length === 1
            ? `${lang.DELETE_REPORT_CONFIRM}\n\n${reports[0].name}`
            : `${lang.DELETE_REPORTS_CONFIRM}\n\n${reports.map(r => r.name).join('\n')}`;
        return notificationService.confirm(lang.DELETE_REPORT, question)
            .then(button => (String(button) === 'Yes' ? forEach(reports, r => api.deleteReport(r.id)) : undefined))
            .catch(handleError);
    };

    if (error) {
        return (
            <StackView direction={STACK_DIRECTION.column} style={pageStyle}>
                <Text view={TEXT_VIEW.error}>{error}</Text>
            </StackView>
        );
    }

    if (!catalog) {
        return <PortalSpinner />;
    }

    return (
        <div style={pageStyle}>
            {view.mode === 'history'
                ? <RunHistory report={view.report} onBack={() => setView({ mode: 'list' })} />
                : (
                    <ReportList
                        key={listKey}
                        onCreate={() => wizardActions.activate({})}
                        onEdit={report => wizardActions.activate({ reportId: report.id })}
                        onDuplicate={report => wizardActions.activate({ copyFromId: report.id })}
                        onSaveAsTemplate={report => templateDialogActions.activate(report)}
                        onHistory={report => setView({ mode: 'history', report })}
                        onLastRunDetails={openLastRunDetails}
                        onRun={reports => forEach(reports, r => api.runReport(r.id))}
                        onDownloadLatest={downloadLatest}
                        onDelete={deleteReports}
                        onSetScheduling={(reports, enabled) => forEach(reports, r => api.setScheduling(r.id, enabled))}
                    />
                )}
            {wizard}
            {templateDialog}
            {runDetails}
        </div>
    );
};

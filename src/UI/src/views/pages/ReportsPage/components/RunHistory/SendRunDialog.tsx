/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useState } from 'react';
import {
    ACTION_VIEW,
    DIALOG_SIZE,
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

import { formatDateTime, getErrorMessage, useReportBuilderApi } from '../../helpers';
import { fieldLabelStyle } from '../../styles';
import { isValidEmail, parseRecipients } from '../ReportWizard/EmailStep';

import type { Report, ReportRun } from '../../interfaces';

const MAX_RECIPIENTS = 50;

export interface SendRunDialogProps {
    report: Report;
    run: ReportRun;
    deactivate: () => void;
    onSent: () => void;
}

/**
 * Emails a run's file. Recipients start as the report's and can be changed for this send only,
 * so a report without email delivery can still be sent.
 */
export const SendRunDialog: React.FC<SendRunDialogProps> = ({ report, run, deactivate, onSent }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();
    const [text, setText] = useState(report.email.recipients.join(', '));
    const [error, setError] = useState<string | null>(null);
    const [sending, setSending] = useState(false);

    const send = () => {
        const recipients = parseRecipients(text);
        const invalid = recipients.find(r => !isValidEmail(r));
        if (recipients.length === 0) {
            setError(lang.SEND_RECIPIENTS_REQUIRED);
            return;
        }
        if (invalid) {
            setError(lang.RECIPIENT_INVALID.replace('{0}', invalid));
            return;
        }
        if (recipients.length > MAX_RECIPIENTS) {
            setError(lang.SEND_TOO_MANY_RECIPIENTS.replace('{0}', String(MAX_RECIPIENTS)));
            return;
        }
        setSending(true);
        setError(null);
        api.sendRun(report.id, run.id, recipients)
            .then((sent) => {
                deactivate();
                onSent();
                notificationService.success(lang.SEND_REPORT, lang.SENT_TO.replace('{0}', sent.emailedTo.join(', ')));
            })
            // Shown here so the recipients can be corrected and the file sent again.
            .catch(e => setError(getErrorMessage(e)))
            .finally(() => setSending(false));
    };

    return (
        <VspcDialog
            header={lang.SEND_REPORT}
            title={`${report.name} · ${formatDateTime(run.startedUtc)}`}
            onRequestClose={deactivate}
            loading={sending}
            actions={[
                { text: lang.SEND, onClick: send, disabled: sending },
                { text: lang.CANCEL, onClick: deactivate, view: ACTION_VIEW.secondary },
            ]}
            size={{ width: DIALOG_SIZE.m, height: DIALOG_SIZE.auto }}
        >
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                <Text view={TEXT_VIEW.secondary}>
                    {report.email.recipients.length > 0 ? lang.SEND_REPORT_DESCRIPTION : lang.SEND_REPORT_NO_RECIPIENTS}
                </Text>
                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                    <div style={{ ...fieldLabelStyle, minWidth: 110 }}><Text>{`${lang.RECIPIENTS}:`}</Text></div>
                    <TextInputKit
                        value={text}
                        onChange={(value) => { setText(value); setError(null); }}
                        placeholder='name@example.com, team@example.com'
                        size='420px'
                        error={!!error}
                    />
                </StackView>
                {error && <Text view={TEXT_VIEW.error}>{error}</Text>}
            </StackView>
        </VspcDialog>
    );
};

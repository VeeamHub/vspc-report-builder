/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useState } from 'react';
import {
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    StatusIcon,
    STATUSES,
    StepLayout,
    Text,
    TEXT_VIEW,
    TextInputKit,
    ToggleKit,
    useGlobalLang,
} from '@veeam-vspc/shared/components';
import { ICON_SIZES } from '@veeam-vspc/shared/icons';

import type { WizardStepData } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { getErrorMessage, useReportBuilderApi } from '../../helpers';
import { fieldLabelStyle } from '../../styles';

import type { EmailSettings, ReportInput } from '../../interfaces';

/** Splits a free-text recipient list on commas, semicolons and whitespace. */
export const parseRecipients = (text: string): string[] =>
    text.split(/[,;\s]+/).map(r => r.trim()).filter(Boolean);

// Same rule as the service: one bare address, no display name.
export const isValidEmail = (address: string): boolean => /^[^\s@<>(),;:"]+@[^\s@<>(),;:"]+\.[^\s@<>(),;:"]+$/.test(address);

interface EmailStepProps {
    step: WizardStepData<ReportInput>;
    update: (patch: Partial<ReportInput>) => void;
}

const SmtpStatus: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const api = useReportBuilderApi();
    const [settings, setSettings] = useState<EmailSettings | null>(null);
    const [error, setError] = useState<string | null>(null);

    useEffect(() => {
        api.getEmailSettings().then(setSettings).catch(e => setError(getErrorMessage(e)));
    }, [api]);

    if (!settings && !error) {
        return null;
    }

    let status = STATUSES.info;
    let text: string;
    if (error) {
        status = STATUSES.error;
        text = error;
    } else if (settings!.source === 'Custom') {
        const { host, port, from } = settings!.custom;
        if (!host || !from) {
            status = STATUSES.warning;
            text = lang.SMTP_CUSTOM_INCOMPLETE;
        } else {
            text = lang.SMTP_VIA_CUSTOM.replace('{0}', `${host}:${port}`);
        }
    } else if (settings!.error) {
        status = STATUSES.error;
        text = settings!.error;
    } else if (!settings!.vspcConfigured) {
        status = STATUSES.warning;
        text = lang.SMTP_NOT_CONFIGURED;
    } else if (settings!.usesOAuth2) {
        status = STATUSES.warning;
        text = lang.SMTP_OAUTH;
    } else if (settings!.userName && !settings!.passwordSet) {
        status = STATUSES.warning;
        text = lang.SMTP_PASSWORD_MISSING.replace('{0}', settings!.userName);
    } else {
        text = lang.SMTP_VIA.replace('{0}', settings!.serverAddress ?? '');
    }

    return (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
            <StatusIcon status={status} size={ICON_SIZES.m} />
            <Text>{text}</Text>
        </StackView>
    );
};

export const EmailStep: React.FC<EmailStepProps> = ({ step, update }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { email } = step.data;
    // Keep the typed text as-is (including a trailing comma) and store the parsed list.
    const [recipientsText, setRecipientsText] = useState(() => email.recipients.join(', '));

    const field = (label: string, control: React.ReactNode, hint?: string) => (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.start}>
            <div style={{ ...fieldLabelStyle, paddingTop: 8 }}><Text>{`${label}:`}</Text></div>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
                {control}
                {hint && <Text view={TEXT_VIEW.secondary}>{hint}</Text>}
            </StackView>
        </StackView>
    );

    return (
        <StepLayout title={lang.STEP_EMAIL} description={lang.STEP_EMAIL_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.l}>
                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                    <ToggleKit value={email.enabled} onChange={enabled => update({ email: { ...email, enabled } })} showSuffix />
                    <Text>{lang.EMAIL_ENABLE}</Text>
                </StackView>

                {field(lang.RECIPIENTS, (
                    <TextInputKit
                        value={recipientsText}
                        onChange={(text) => {
                            setRecipientsText(text);
                            update({ email: { ...email, recipients: parseRecipients(text) } });
                        }}
                        placeholder='ops@example.com, manager@example.com'
                        size='520px'
                    />
                ), lang.RECIPIENTS_HINT)}

                {field(lang.SUBJECT, (
                    <TextInputKit
                        value={email.subject ?? ''}
                        onChange={subject => update({ email: { ...email, subject } })}
                        placeholder='%report% - %date%'
                        maxLength={256}
                        size='520px'
                    />
                ), lang.SUBJECT_HINT)}

                <SmtpStatus />
            </StackView>
        </StepLayout>
    );
};

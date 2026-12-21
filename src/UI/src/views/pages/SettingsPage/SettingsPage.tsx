/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useState } from 'react';
import {
    BoxBorderRadius,
    BoxWidth,
    Button,
    BUTTON_VIEW,
    ComboboxKit,
    ContentBox,
    NumberInputKit,
    PasswordInputKit,
    PortalSpinner,
    RadiobuttonKit,
    StackView,
    StatusIcon,
    STATUSES,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_SIZE,
    TEXT_VIEW,
    TEXT_WEIGHT,
    TextInputKit,
    useGlobalLang,
    useGlobalServices,
} from '@veeam-vspc/shared/components';
import { ArrowReset, Delete, ICON_SIZES, MailArrowForward, Save } from '@veeam-vspc/shared/icons';

import type { ReportBuilderLang } from 'configs/languages';

import { getErrorMessage, useReportBuilderApi } from '../ReportsPage/helpers';
import { isValidEmail } from '../ReportsPage/components/ReportWizard/EmailStep';
import { fieldLabelStyle } from '../ReportsPage/styles';

import type { CustomSmtpSettings, EmailSettings, RunLogLevel, SmtpSource, TlsMode } from '../ReportsPage/interfaces';

const pageStyle: React.CSSProperties = { padding: '0 16px 16px' };

// The same TLS modes VSPC offers for its own SMTP server.
const tlsModes: { value: TlsMode; text: string; }[] = [
    { value: 'startTls', text: 'STARTTLS (usually port 587)' },
    { value: 'sslOnConnect', text: 'SSL/TLS on connect (usually port 465)' },
    { value: 'startTlsWhenAvailable', text: 'STARTTLS when available' },
    { value: 'auto', text: 'Automatic' },
    { value: 'none', text: 'None (unencrypted)' },
];

type CustomDraft = Omit<CustomSmtpSettings, 'passwordSet'>;

/**
 * Which warning a custom TLS mode needs, matching the service's check. MailKit's "auto" uses SSL on port 465 and
 * otherwise STARTTLS only when the server offers it.
 */
const unencryptedWarning = (tlsMode: TlsMode, port: number, lang: ReportBuilderLang): string | null => {
    if (tlsMode === 'none') {
        return lang.TLS_UNENCRYPTED;
    }
    if (tlsMode === 'startTlsWhenAvailable' || (tlsMode === 'auto' && port !== 465)) {
        return lang.TLS_UNENCRYPTED_FALLBACK;
    }
    return null;
};

const SecurityWarning: React.FC<{ text: string; }> = ({ text }) => (
    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center}>
        <StatusIcon status={STATUSES.warning} size={ICON_SIZES.m} />
        <Text>{text}</Text>
    </StackView>
);

const logLevels: RunLogLevel[] = ['Error', 'Warning', 'Information', 'Debug'];

const DEFAULT_LOG_LEVEL: RunLogLevel = 'Information';

/** Log level: decides how much future report runs record for the run details window. */
const RunDetailsSettings: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();
    const [saved, setSaved] = useState<RunLogLevel | null>(null);
    const [level, setLevel] = useState<RunLogLevel>('Information');
    const [busy, setBusy] = useState(false);

    useEffect(() => {
        api.getGeneralSettings()
            .then((settings) => {
                setSaved(settings.runLogLevel);
                setLevel(settings.runLogLevel);
            })
            .catch(e => notificationService.error(null, getErrorMessage(e)));
    }, [api]);

    const label: Record<RunLogLevel, string> = {
        Error: lang.LEVEL_ERROR,
        Warning: lang.LEVEL_WARNING,
        Information: lang.LEVEL_INFORMATION,
        Debug: lang.LEVEL_DEBUG,
    };
    const save = (runLogLevel: RunLogLevel = level) => {
        setBusy(true);
        api.saveGeneralSettings({ runLogLevel })
            .then((settings) => {
                setSaved(settings.runLogLevel);
                setLevel(settings.runLogLevel);
                notificationService.success(lang.LOG_LEVEL_TITLE, lang.SETTINGS_SAVED_GENERAL);
            })
            .catch(e => notificationService.error(lang.LOG_LEVEL_TITLE, getErrorMessage(e)))
            .finally(() => setBusy(false));
    };

    return (
        <ContentBox borderRadius={BoxBorderRadius.L} width={BoxWidth.Full}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                <Text size={TEXT_SIZE.l} weight={TEXT_WEIGHT.semiBold}>{lang.LOG_LEVEL_TITLE}</Text>
                <Text view={TEXT_VIEW.secondary}>{lang.RUN_DETAILS_SETTINGS_DESCRIPTION}</Text>
                {saved === null
                    ? <PortalSpinner />
                    : (
                        <>
                            <Row label={lang.LEVEL_FIELD}>
                                <ComboboxKit
                                    data={logLevels}
                                    value={level}
                                    valueGetter={option => option}
                                    textGetter={option => label[option]}
                                    onChange={value => value && setLevel(value)}
                                    size='240px'
                                />
                            </Row>
                            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m}>
                                <Button ui={BUTTON_VIEW.primary} iconBefore={<Save />} disabled={busy || level === saved} onClick={() => save()}>
                                    {lang.SAVE}
                                </Button>
                                {/* Saves Information right away; if it is already saved, only the unsaved selection is put back. */}
                                <Button
                                    ui={BUTTON_VIEW.secondary}
                                    iconBefore={<ArrowReset />}
                                    disabled={busy || (level === DEFAULT_LOG_LEVEL && saved === DEFAULT_LOG_LEVEL)}
                                    onClick={() => (saved === DEFAULT_LOG_LEVEL ? setLevel(DEFAULT_LOG_LEVEL) : save(DEFAULT_LOG_LEVEL))}
                                >
                                    {lang.RESET_TO_DEFAULT}
                                </Button>
                            </StackView>
                        </>
                    )}
            </StackView>
        </ContentBox>
    );
};

const Row: React.FC<{ label: string; children: React.ReactNode; hint?: string; }> = ({ label, children, hint }) => (
    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.start}>
        <div style={{ ...fieldLabelStyle, paddingTop: 8 }}><Text>{`${label}:`}</Text></div>
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs} style={{ minWidth: 0 }}>
            {children}
            {hint && <Text view={TEXT_VIEW.secondary}>{hint}</Text>}
        </StackView>
    </StackView>
);

const ReadOnly: React.FC<{ value?: string | null; fallback: string; }> = ({ value, fallback }) => (
    <div style={{ paddingTop: 8 }}>{value ? <Text>{value}</Text> : <Text view={TEXT_VIEW.secondary}>{fallback}</Text>}</div>
);

export const SettingsPage: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const { notificationService } = useGlobalServices();
    const api = useReportBuilderApi();

    const [settings, setSettings] = useState<EmailSettings | null>(null);
    const [source, setSource] = useState<SmtpSource>('Vspc');
    const [vspcPassword, setVspcPassword] = useState('');
    const [vspcFrom, setVspcFrom] = useState('');
    const [custom, setCustom] = useState<CustomDraft>({ host: '', port: 587, tlsMode: 'startTls', userName: '', from: '', senderName: '' });
    const [customPassword, setCustomPassword] = useState('');
    const [testTo, setTestTo] = useState('');
    const [busy, setBusy] = useState(false);

    const load = () => api.getEmailSettings()
        .then((loaded) => {
            setSettings(loaded);
            setSource(loaded.source);
            setVspcFrom(loaded.from ?? '');
            setCustom({
                host: loaded.custom.host ?? '',
                port: loaded.custom.port || 587,
                tlsMode: loaded.custom.tlsMode ?? 'startTls',
                userName: loaded.custom.userName ?? '',
                from: loaded.custom.from ?? '',
                senderName: loaded.custom.senderName ?? '',
            });
        })
        .catch(e => notificationService.error(null, getErrorMessage(e)));

    useEffect(() => {
        load();
    }, [api]);

    const updateCustom = (patch: Partial<CustomDraft>) => setCustom(current => ({ ...current, ...patch }));

    // Messages are shown after the spinner is gone, so they are not awaited inside run().
    const run = (action: () => Promise<unknown>) => {
        setBusy(true);
        return action()
            .catch(e => notificationService.error(lang.EMAIL_DELIVERY, getErrorMessage(e)))
            .finally(() => setBusy(false));
    };

    const validate = (): string | null => {
        if (source === 'Vspc') {
            return vspcFrom.trim() && !isValidEmail(vspcFrom.trim()) ? lang.RECIPIENT_INVALID.replace('{0}', vspcFrom.trim()) : null;
        }
        if (!custom.host?.trim()) {
            return lang.HOST_REQUIRED;
        }
        if (!custom.from?.trim()) {
            return lang.FROM_REQUIRED;
        }
        return isValidEmail(custom.from.trim()) ? null : lang.RECIPIENT_INVALID.replace('{0}', custom.from.trim());
    };

    const save = (clear: { vspc?: boolean; custom?: boolean; } = {}) => run(async () => {
        const problem = validate();
        if (problem) {
            notificationService.warning(lang.EMAIL_DELIVERY, problem);
            return;
        }
        await api.saveEmailSettings({
            source,
            password: vspcPassword || null,
            clearPassword: clear.vspc ?? false,
            from: vspcFrom.trim() || null,
            custom: {
                ...custom,
                host: custom.host?.trim() || null,
                from: custom.from?.trim() || null,
                password: customPassword || null,
                clearPassword: clear.custom ?? false,
            },
        });
        setVspcPassword('');
        setCustomPassword('');
        await load();
        notificationService.success(lang.EMAIL_DELIVERY, lang.SETTINGS_SAVED);
    });

    // Clearing stops email delivery for servers that need a sign-in, so ask first.
    const clearPassword = (which: 'vspc' | 'custom') => notificationService.confirm(lang.CLEAR_PASSWORD, lang.CLEAR_PASSWORD_CONFIRM)
        .then(button => (String(button) === 'Yes' ? save({ [which]: true }) : undefined));

    const sendTest = () => run(async () => {
        const to = testTo.trim();
        if (!isValidEmail(to)) {
            notificationService.warning(lang.EMAIL_DELIVERY, lang.RECIPIENT_INVALID.replace('{0}', to));
            return;
        }
        await api.sendTestEmail(to);
        notificationService.success(lang.EMAIL_DELIVERY, lang.TEST_EMAIL_SENT.replace('{0}', to));
    });

    if (!settings) {
        return <PortalSpinner />;
    }

    const passwordField = (value: string, onChange: (v: string) => void, isSet: boolean, which: 'vspc' | 'custom', hint: string) => (
        <Row label={lang.PASSWORD} hint={hint}>
            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                <PasswordInputKit
                    value={value}
                    onChange={onChange}
                    placeholder={isSet ? lang.PASSWORD_SAVED : lang.PASSWORD_NONE}
                    autocomplete='new-password'
                    hasEye
                    size='420px'
                />
                {isSet && (
                    <Button ui={BUTTON_VIEW.tertiary} iconBefore={<Delete />} disabled={busy} onClick={() => clearPassword(which)}>
                        {lang.CLEAR_PASSWORD}
                    </Button>
                )}
            </StackView>
        </Row>
    );

    const sourceOption = (value: SmtpSource, label: string, description: string) => (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xxs}>
            <RadiobuttonKit name='smtp-source' value={value} checked={source === value} onChange={() => setSource(value)}>
                {label}
            </RadiobuttonKit>
            <div style={{ paddingLeft: 24 }}><Text view={TEXT_VIEW.secondary}>{description}</Text></div>
        </StackView>
    );

    const customTlsWarning = unencryptedWarning(custom.tlsMode, custom.port, lang);

    // The saved source decides where test messages go, so testing is only offered once changes are saved.
    const unsavedSource = source !== settings.source;

    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.l} style={pageStyle}>
            <ContentBox borderRadius={BoxBorderRadius.L} width={BoxWidth.Full}>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                    <Text size={TEXT_SIZE.l} weight={TEXT_WEIGHT.semiBold}>{lang.EMAIL_DELIVERY}</Text>
                    <Text view={TEXT_VIEW.secondary}>{lang.EMAIL_DELIVERY_DESCRIPTION}</Text>

                    <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s}>
                        {sourceOption('Vspc', lang.SMTP_SOURCE_VSPC, lang.SMTP_SOURCE_VSPC_DESCRIPTION)}
                        {sourceOption('Custom', lang.SMTP_SOURCE_CUSTOM, lang.SMTP_SOURCE_CUSTOM_DESCRIPTION)}
                    </StackView>

                    {source === 'Vspc' && (
                        <>
                            {settings.error && <Text view={TEXT_VIEW.error}>{settings.error}</Text>}
                            {!settings.error && !settings.vspcConfigured && <Text view={TEXT_VIEW.error}>{lang.SMTP_NOT_CONFIGURED}</Text>}
                            {settings.usesOAuth2 && <Text view={TEXT_VIEW.error}>{lang.SMTP_OAUTH}</Text>}
                            <Row label={lang.SMTP_SERVER}><ReadOnly value={settings.serverAddress} fallback={lang.NOT_CONFIGURED} /></Row>
                            <Row label={lang.TLS_MODE}><ReadOnly value={settings.tlsMode} fallback={lang.NOT_CONFIGURED} /></Row>
                            {settings.tlsUnencrypted && <SecurityWarning text={lang.TLS_UNENCRYPTED_VSPC} />}
                            <Row label={lang.USER_NAME}><ReadOnly value={settings.userName} fallback={lang.NOT_CONFIGURED} /></Row>
                            {passwordField(vspcPassword, setVspcPassword, settings.passwordSet, 'vspc', lang.VSPC_PASSWORD_HINT)}
                            <Row label={lang.FROM}>
                                <TextInputKit value={vspcFrom} onChange={setVspcFrom} placeholder='you@example.com' size='420px' />
                            </Row>
                        </>
                    )}

                    {source === 'Custom' && (
                        <>
                            <Row label={lang.SMTP_SERVER}>
                                <TextInputKit value={custom.host ?? ''} onChange={host => updateCustom({ host })} placeholder='smtp.example.com' size='420px' />
                            </Row>
                            <Row label={lang.PORT}>
                                <NumberInputKit value={custom.port} minValue={1} maxValue={65535} onChange={port => updateCustom({ port: port ?? 587 })} size='200px' />
                            </Row>
                            <Row label={lang.TLS_MODE}>
                                <ComboboxKit
                                    data={tlsModes}
                                    value={custom.tlsMode}
                                    valueGetter={option => option.value}
                                    textGetter={option => option.text}
                                    onChange={tlsMode => tlsMode && updateCustom({ tlsMode })}
                                    size='420px'
                                />
                            </Row>
                            {customTlsWarning && <SecurityWarning text={customTlsWarning} />}
                            <Row label={lang.USER_NAME}>
                                <TextInputKit value={custom.userName ?? ''} onChange={userName => updateCustom({ userName })} autocomplete='off' size='420px' />
                            </Row>
                            {passwordField(customPassword, setCustomPassword, settings.custom.passwordSet, 'custom', lang.PASSWORD_HINT_CUSTOM)}
                            <Row label={lang.FROM}>
                                <TextInputKit value={custom.from ?? ''} onChange={from => updateCustom({ from })} placeholder='you@example.com' size='420px' />
                            </Row>
                            <Row label={lang.SENDER_NAME} hint={lang.SENDER_NAME_HINT}>
                                <TextInputKit value={custom.senderName ?? ''} onChange={senderName => updateCustom({ senderName })} placeholder='Report Builder' size='420px' />
                            </Row>
                        </>
                    )}

                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m}>
                        <Button ui={BUTTON_VIEW.primary} iconBefore={<Save />} disabled={busy} onClick={() => save()}>{lang.SAVE}</Button>
                    </StackView>
                </StackView>
            </ContentBox>

            <ContentBox borderRadius={BoxBorderRadius.L} width={BoxWidth.Full}>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%' }}>
                    <Text size={TEXT_SIZE.l} weight={TEXT_WEIGHT.semiBold}>{lang.TEST_EMAIL}</Text>
                    <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                        <div style={fieldLabelStyle}><Text>{`${lang.TEST_EMAIL_TO}:`}</Text></div>
                        <TextInputKit value={testTo} onChange={setTestTo} placeholder='you@example.com' size='420px' />
                        <Button ui={BUTTON_VIEW.secondary} iconBefore={<MailArrowForward />} disabled={busy || unsavedSource} onClick={sendTest}>
                            {lang.TEST_EMAIL}
                        </Button>
                    </StackView>
                    {unsavedSource && <Text view={TEXT_VIEW.secondary}>{lang.TEST_AFTER_SAVE}</Text>}
                </StackView>
            </ContentBox>

            <RunDetailsSettings />

            {busy && <PortalSpinner delayTime={300} />}
        </StackView>
    );
};

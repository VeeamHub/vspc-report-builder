/**
 * Copyright © Veeam Software Group GmbH.
 */

export interface MetricSource {
    metricId: string;
    parameter: string;
    field: string;
}

export interface MetricNode {
    id: string;
    name: string;
    description?: string | null;
    path?: string | null;
    paged?: boolean | null;
    source?: MetricSource | null;
    children?: MetricNode[] | null;
}

export interface MetricCatalog {
    version?: string | null;
    sections: MetricNode[];
}

export enum ReportFormat {
    Json = 'Json',
    Csv = 'Csv',
}

export enum ScheduleFrequency {
    Hourly = 'Hourly',
    Daily = 'Daily',
    Weekly = 'Weekly',
    Monthly = 'Monthly',
}

export const DAYS_OF_WEEK = ['Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday'] as const;

export type DayOfWeek = typeof DAYS_OF_WEEK[number];

export type ReportRunStatus = 'Running' | 'Success' | 'PartialSuccess' | 'Failed';

export interface ReportSchedule {
    enabled: boolean;
    frequency: ScheduleFrequency;
    time: string;
    daysOfWeek: DayOfWeek[];
    dayOfMonth: number;
    timeZoneId: string;
}

export enum ReportScopeMode {
    All = 'All',
    Selected = 'Selected',
}

export interface ReportScope {
    mode: ReportScopeMode;
    companyUids: string[];
    resellerUids: string[];
}

export interface ReportEmail {
    enabled: boolean;
    recipients: string[];
    subject?: string | null;
}

export interface Organization {
    uid: string;
    name: string;
    type: 'Company' | 'Reseller';
    resellerName?: string | null;
}

export type SmtpSource = 'Vspc' | 'Custom';

export type TlsMode = 'auto' | 'none' | 'sslOnConnect' | 'startTls' | 'startTlsWhenAvailable';

export interface CustomSmtpSettings {
    host?: string | null;
    port: number;
    tlsMode: TlsMode;
    userName?: string | null;
    from?: string | null;
    senderName?: string | null;
    passwordSet: boolean;
}

export interface EmailSettingsInput {
    source: SmtpSource;
    password?: string | null;
    clearPassword?: boolean;
    from?: string | null;
    custom?: Omit<CustomSmtpSettings, 'passwordSet'> & { password?: string | null; clearPassword?: boolean; };
}

export interface EmailSettings {
    source: SmtpSource;
    custom: CustomSmtpSettings;
    vspcConfigured: boolean;
    serverAddress?: string | null;
    tlsMode?: string | null;
    /** True if VSPC's TLS mode can send mail unencrypted. */
    tlsUnencrypted?: boolean;
    userName?: string | null;
    usesOAuth2: boolean;
    vspcFrom?: string | null;
    from?: string | null;
    passwordSet: boolean;
    error?: string | null;
}

export interface ReportInput {
    name: string;
    description?: string | null;
    format: ReportFormat;
    metrics: string[];
    schedule: ReportSchedule;
    retentionCount: number;
    scope: ReportScope;
    email: ReportEmail;
}

export interface Report extends ReportInput {
    id: string;
    createdUtc: string;
    createdBy?: string | null;
    createdByName?: string | null;
    updatedUtc: string;
    updatedBy?: string | null;
    updatedByName?: string | null;
    nextRunUtc?: string | null;
    lastRunUtc?: string | null;
    lastRunStatus?: ReportRunStatus | null;
    isRunning: boolean;
}

/** A reusable starting point for reports: only a name, a description and the ordered metric list. */
export interface ReportTemplate {
    id: string;
    name: string;
    description?: string | null;
    /** Starts at 1 and goes up by one each time the template changes; set by the service, never typed in. */
    version: number;
    metrics: string[];
    /** When the template was last saved, edited or imported; missing for templates saved before 1.0.17. */
    modifiedUtc?: string | null;
    modifiedBy?: string | null;
    modifiedByName?: string | null;
}

/** A template that ships with the plugin; read-only. */
export interface BuiltInTemplate {
    /** Stable ID such as "daily-health-check". */
    id: string;
    name: string;
    category: string;
    description?: string | null;
    version: number;
    metrics: string[];
}

/** What a template carries into a new report, an export file or an import. */
export type TemplateInput = Pick<ReportTemplate, 'name' | 'description' | 'metrics'>;

/** A template to import; overwrite replaces the existing template with the same name. */
export interface TemplateImportItem extends TemplateInput {
    /** The version in the file; kept when the template is imported as a new one. */
    version?: number | null;
    /**
     * When the template in the file was last modified (ISO, UTC). Shown to help decide whether to overwrite; not sent to the service,
     * since an imported template's Last Modified is the time of the import.
     */
    lastModified?: string | null;
    overwrite?: boolean;
}

export interface TemplateImportResult {
    imported: { template: ReportTemplate; requestedName: string; overwritten: boolean; skippedMetrics: string[]; }[];
    rejected: { name?: string | null; message: string; }[];
}

export type RunLogLevel = 'Error' | 'Warning' | 'Information' | 'Debug';

export interface RunLogEntry {
    timeUtc: string;
    level: RunLogLevel;
    message: string;
}

export interface GeneralSettings {
    runLogLevel: RunLogLevel;
}

export interface ReportRun {
    id: string;
    reportId: string;
    trigger: 'Schedule' | 'Manual';
    status: ReportRunStatus;
    startedUtc: string;
    finishedUtc?: string | null;
    format: ReportFormat;
    fileName?: string | null;
    fileSizeBytes?: number | null;
    messages: string[];
    emailedUtc?: string | null;
    emailedTo: string[];
    log?: RunLogEntry[] | null;
    logLevel?: RunLogLevel | null;
}

export interface TimeZoneOption {
    id: string;
    displayName: string;
    /** The VSPC server's own time zone; new reports use it unless changed. */
    isServerTimeZone?: boolean;
}

export interface ReportFileContent {
    fileName: string;
    contentType: string;
    content: string;
}

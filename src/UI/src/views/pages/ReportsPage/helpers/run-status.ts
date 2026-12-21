/**
 * Copyright © Veeam Software Group GmbH.
 */

import { STATUSES } from '@veeam-vspc/shared/components';

import type { ReportBuilderLang } from 'configs/languages';

import type { ReportRunStatus } from '../interfaces';

/** Maps a run status to the VSPC status icon type and its label (PartialSuccess is shown as a warning, as VSPC does). */
export const describeRunStatus = (status: ReportRunStatus, lang: ReportBuilderLang): { status: STATUSES; text: string; } => {
    switch (status) {
        case 'Success':
            return { status: STATUSES.success, text: lang.STATUS_SUCCESS };
        case 'PartialSuccess':
            return { status: STATUSES.warning, text: lang.STATUS_PARTIAL_SUCCESS };
        case 'Failed':
            return { status: STATUSES.error, text: lang.STATUS_FAILED };
        default:
            return { status: STATUSES.info, text: lang.STATUS_RUNNING };
    }
};

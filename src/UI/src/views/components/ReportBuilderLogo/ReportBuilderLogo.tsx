/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';

import { reportBuilderLogoDataUrl } from '../../../images/report-builder-logo';

export interface ReportBuilderLogoProps {
    /** Width and height in pixels; 32 matches ICON_SIZES.xl used for the VSPC product logo in the top bar. */
    size?: number;
}

/**
 * The Report Builder icon for the portal top bar. The PNG is used as a mask over currentColor, so the icon is drawn in
 * the top bar's text color (white on the blue bar), as the VSPC product logo it replaces is.
 */
export const ReportBuilderLogo: React.FC<ReportBuilderLogoProps> = ({ size = 32 }) => {
    const mask = `url("${reportBuilderLogoDataUrl}") center / contain no-repeat`;
    return (
        <span
            role='img'
            aria-label='Report Builder'
            style={{
                display: 'inline-block',
                width: size,
                height: size,
                minWidth: size,
                backgroundColor: 'currentColor',
                mask,
                WebkitMask: mask,
            }}
        />
    );
};

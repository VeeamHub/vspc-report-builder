/**
 * Copyright © Veeam Software Group GmbH.
 */

import type { CSSProperties } from 'react';

export const panelStyle: CSSProperties = {
    border: '1px solid rgba(128, 128, 128, 0.35)',
    borderRadius: 4,
    padding: 8,
    overflow: 'auto',
};

export const tableStyle: CSSProperties = {
    width: '100%',
    borderCollapse: 'collapse',
};

export const headerCellStyle: CSSProperties = {
    textAlign: 'left',
    padding: '6px 8px',
    borderBottom: '1px solid rgba(128, 128, 128, 0.5)',
    fontWeight: 600,
    whiteSpace: 'nowrap',
};

export const sortableHeaderCellStyle: CSSProperties = {
    ...headerCellStyle,
    cursor: 'pointer',
    userSelect: 'none',
};

export const cellStyle: CSSProperties = {
    padding: '6px 8px',
    borderBottom: '1px solid rgba(128, 128, 128, 0.2)',
    verticalAlign: 'middle',
};

export const fieldLabelStyle: CSSProperties = {
    minWidth: 180,
};

/** Keeps a grid cell on one line; the full text goes in a title tooltip. */
export const singleLineCellStyle: CSSProperties = {
    display: 'block',
    overflow: 'hidden',
    textOverflow: 'ellipsis',
    whiteSpace: 'nowrap',
    minWidth: 0,
};

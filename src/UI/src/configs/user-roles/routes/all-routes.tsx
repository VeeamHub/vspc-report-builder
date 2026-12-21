/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';
import { Icon } from '@veeam-vspc/shared/components';
import { RouteLevels } from '@veeam-vspc/shared/vspc/stores';
import { DocumentMultiple, DocumentTable, Settings } from '@veeam-vspc/shared/icons';

import type { VspcAppRouteItem } from '@veeam-vspc/shared/components';

import { RouteIds } from '../../enums';
import { ReportsPage } from 'views/pages/ReportsPage';
import { SettingsPage } from 'views/pages/SettingsPage';
import { TemplatesPage } from 'views/pages/TemplatesPage';

import type { ReportBuilderLang } from '../../languages';

export const ReportsPageRoute = {
    path: '',
    exact: true,
    index: true,
    component: ReportsPage,
    navIcon: () => <Icon src={<DocumentTable />} />,
    level: RouteLevels.NavMenuItem,
    navNameKey: 'REPORTS' as ReportBuilderLang['REPORTS'],
};

export const TemplatesPageRoute = {
    path: 'templates',
    component: TemplatesPage,
    navIcon: () => <Icon src={<DocumentMultiple />} />,
    level: RouteLevels.NavMenuItem,
    navNameKey: 'TEMPLATES' as ReportBuilderLang['TEMPLATES'],
};

export const SettingsPageRoute = {
    path: 'settings',
    component: SettingsPage,
    navIcon: () => <Icon src={<Settings />} />,
    level: RouteLevels.NavMenuItem,
    navNameKey: 'SETTINGS' as ReportBuilderLang['SETTINGS'],
};

export const allRoutes: Record<RouteIds, VspcAppRouteItem> = {
    [RouteIds.Reports]: ReportsPageRoute,
    [RouteIds.Templates]: TemplatesPageRoute,
    [RouteIds.Settings]: SettingsPageRoute,
};

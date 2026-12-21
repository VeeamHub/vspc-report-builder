/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useEffect, useMemo, useState } from 'react';
import {
    Grid,
    GridSortDirections,
    PortalSpinner,
    RadiobuttonKit,
    Search,
    SortingMode,
    StackView,
    STACK_DIRECTION,
    STACK_GAP,
    StepLayout,
    Text,
    TEXT_VIEW,
    Toolbar,
    TOOLBAR_ITEM_TYPE,
    useGlobalLang,
} from '@veeam-vspc/shared/components';

import type { GridColumnProps, WizardStepData } from '@veeam-vspc/shared/components';
import type { ReportBuilderLang } from 'configs/languages';

import { getErrorMessage, useReportBuilderApi } from '../../helpers';
import { ReportScopeMode } from '../../interfaces';

import type { Organization, ReportInput } from '../../interfaces';

interface OrganizationFilter {
    search?: string;
}

interface ScopeStepProps {
    step: WizardStepData<ReportInput>;
    update: (patch: Partial<ReportInput>) => void;
}

const SearchToolbar: React.FC = () => {
    const lang = useGlobalLang<ReportBuilderLang>();
    return (
        <Toolbar
            items={[{ type: TOOLBAR_ITEM_TYPE.customControl, render: () => <Search name={'search'} placeholder={lang.SEARCH_ORGANIZATION} /> }]}
        />
    );
};

export const ScopeStep: React.FC<ScopeStepProps> = ({ step, update }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const api = useReportBuilderApi();
    const { scope } = step.data;
    const [organizations, setOrganizations] = useState<Organization[] | null>(null);
    const [error, setError] = useState<string | null>(null);

    useEffect(() => {
        api.getOrganizations().then(setOrganizations).catch(e => setError(getErrorMessage(e)));
    }, [api]);

    const columns = useMemo<GridColumnProps<Organization>[]>(() => [
        { id: 'name', title: lang.ORGANIZATION, cell: o => o.name, sorterFn: (a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }) },
        { id: 'type', title: lang.TYPE, cell: o => (o.type === 'Reseller' ? lang.RESELLER : lang.COMPANY), sorterFn: (a, b) => a.type.localeCompare(b.type), width: 130 },
        { id: 'reseller', title: lang.RESELLER, cell: o => o.resellerName, defaultValue: '—', isSortable: false },
    ], [lang]);

    const setMode = (mode: ReportScopeMode) => update({ scope: { ...scope, mode } });

    const selectedUids = new Set([...scope.companyUids, ...scope.resellerUids].map(uid => uid.toLowerCase()));

    return (
        <StepLayout title={lang.STEP_COMPANIES} description={lang.STEP_COMPANIES_DESCRIPTION}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m} style={{ width: '100%', height: '100%' }}>
                <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.xs}>
                    <RadiobuttonKit
                        name='scope'
                        value={ReportScopeMode.All}
                        checked={scope.mode === ReportScopeMode.All}
                        onChange={() => setMode(ReportScopeMode.All)}
                    >
                        {lang.SCOPE_ALL}
                    </RadiobuttonKit>
                    <div style={{ paddingLeft: 24 }}><Text view={TEXT_VIEW.secondary}>{lang.SCOPE_ALL_DESCRIPTION}</Text></div>
                    <RadiobuttonKit
                        name='scope'
                        value={ReportScopeMode.Selected}
                        checked={scope.mode === ReportScopeMode.Selected}
                        onChange={() => setMode(ReportScopeMode.Selected)}
                    >
                        {lang.SCOPE_SELECTED}
                    </RadiobuttonKit>
                    <div style={{ paddingLeft: 24 }}><Text view={TEXT_VIEW.secondary}>{lang.SCOPE_SELECTED_DESCRIPTION}</Text></div>
                </StackView>

                {scope.mode === ReportScopeMode.Selected && error && <Text view={TEXT_VIEW.error}>{error}</Text>}
                {scope.mode === ReportScopeMode.Selected && !error && !organizations && <PortalSpinner />}
                {scope.mode === ReportScopeMode.Selected && organizations && (
                    <div style={{ flex: 1, minHeight: 320 }}>
                        <Grid<Organization, unknown, OrganizationFilter>
                            style={{ height: '100%' }}
                            columns={columns}
                            data={({ filter }) => {
                                const term = filter?.search?.trim().toLowerCase();
                                const rows = term ? organizations.filter(o => o.name.toLowerCase().includes(term)) : organizations;
                                return Promise.resolve({ data: rows, meta: { pagingInfo: { total: rows.length, count: rows.length, offset: 0 } } });
                            }}
                            sortingMode={SortingMode.Local}
                            initialState={{
                                sort: { key: 'name', direction: GridSortDirections.Asc },
                                selected: organizations.filter(o => selectedUids.has(o.uid.toLowerCase())),
                            }}
                            selection={{ field: 'uid', checkbox: true, multiple: true }}
                            onSelectionChange={selected => update({
                                scope: {
                                    mode: ReportScopeMode.Selected,
                                    companyUids: selected.filter(o => o.type === 'Company').map(o => o.uid),
                                    resellerUids: selected.filter(o => o.type === 'Reseller').map(o => o.uid),
                                },
                            })}
                            disablePagination
                            disableAutoUpdate
                            texts={{ empty: lang.NO_ORGANIZATIONS }}
                            toolbars={[() => <SearchToolbar />]}
                        />
                    </div>
                )}
            </StackView>
        </StepLayout>
    );
};

/**
 * Copyright © Veeam Software Group GmbH.
 */

import React, { useMemo, useState } from 'react';
import {
    Button,
    BUTTON_VIEW,
    CheckboxKit,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_VIEW,
    TEXT_WEIGHT,
    TextInputKit,
    useGlobalLang,
} from '@veeam-vspc/shared/components';
import { ArrowDown, ArrowUp, ChevronDoubleDown, ChevronDoubleUp, Close } from '@veeam-vspc/shared/icons';

import type { ReportBuilderLang } from 'configs/languages';

import { collectLeafIds, describeMetric, indexMetrics } from '../../helpers';
import { panelStyle } from '../../styles';

import type { MetricCatalog, MetricNode } from '../../interfaces';

export interface MetricPickerProps {
    catalog: MetricCatalog;
    selected: string[];
    onChange: (selected: string[]) => void;
    hasError?: boolean;
}

const matchesSearch = (node: MetricNode, term: string): boolean =>
    node.name.toLowerCase().includes(term)
    || Boolean(node.path?.toLowerCase().includes(term))
    || Boolean(node.children?.some(child => matchesSearch(child, term)));

export const MetricPicker: React.FC<MetricPickerProps> = ({ catalog, selected, onChange, hasError }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const metricIndex = useMemo(() => indexMetrics(catalog.sections), [catalog]);
    const allGroupIds = useMemo(() => {
        const ids: string[] = [];
        const visit = (node: MetricNode) => {
            if (node.children?.length) {
                ids.push(node.id);
                node.children.forEach(visit);
            }
        };
        catalog.sections.forEach(visit);
        return ids;
    }, [catalog]);

    const [expanded, setExpanded] = useState<Set<string>>(() => new Set());
    const [search, setSearch] = useState('');
    const [dragIndex, setDragIndex] = useState<number | null>(null);

    const term = search.trim().toLowerCase();
    const selectedSet = useMemo(() => new Set(selected), [selected]);

    const toggleExpanded = (id: string) => {
        const next = new Set(expanded);
        if (next.has(id)) {
            next.delete(id);
        } else {
            next.add(id);
        }
        setExpanded(next);
    };

    const setLeaves = (leafIds: string[], checked: boolean) => {
        if (checked) {
            onChange([...selected, ...leafIds.filter(id => !selectedSet.has(id))]);
        } else {
            const remove = new Set(leafIds);
            onChange(selected.filter(id => !remove.has(id)));
        }
    };

    const move = (from: number, to: number) => {
        if (to < 0 || to >= selected.length || from === to) {
            return;
        }
        const next = [...selected];
        const [item] = next.splice(from, 1);
        next.splice(to, 0, item);
        onChange(next);
    };

    const renderNode = (node: MetricNode, depth: number): React.ReactNode => {
        if (term && !matchesSearch(node, term)) {
            return null;
        }

        const isGroup = Boolean(node.children?.length);

        if (!isGroup) {
            const leaf = metricIndex.get(node.id);
            const source = leaf?.sourceId ? metricIndex.get(leaf.sourceId) : undefined;
            return (
                <div key={node.id} style={{ padding: `2px 0 2px ${depth * 20 + 22}px` }} title={leaf ? describeMetric(leaf, metricIndex) : undefined}>
                    <CheckboxKit
                        checked={selectedSet.has(node.id)}
                        onChange={checked => setLeaves([node.id], checked)}
                    >
                        {node.name}
                        {source && <span style={{ opacity: 0.6 }}>{` · ${lang.PER_ITEM_OF} ${source.name}`}</span>}
                    </CheckboxKit>
                </div>
            );
        }

        const leafIds = collectLeafIds(node);
        const selectedCount = leafIds.filter(id => selectedSet.has(id)).length;
        const isOpen = Boolean(term) || expanded.has(node.id);

        return (
            <div key={node.id}>
                <div style={{ display: 'flex', alignItems: 'center', padding: `2px 0 2px ${depth * 20}px` }} title={node.description ?? undefined}>
                    <button
                        type='button'
                        onClick={() => toggleExpanded(node.id)}
                        aria-label={node.name}
                        aria-expanded={isOpen}
                        style={{ width: 22, border: 'none', background: 'none', cursor: 'pointer', color: 'inherit', padding: 0 }}
                    >
                        {isOpen ? '▾' : '▸'}
                    </button>
                    <CheckboxKit
                        checked={leafIds.length > 0 && selectedCount === leafIds.length}
                        indeterminate={selectedCount > 0 && selectedCount < leafIds.length}
                        disabled={leafIds.length === 0}
                        onChange={() => setLeaves(leafIds, selectedCount < leafIds.length)}
                    >
                        <b>{node.name}</b>
                    </CheckboxKit>
                </div>
                {isOpen && node.children.map(child => renderNode(child, depth + 1))}
            </div>
        );
    };

    return (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.l} align={STACK_ALIGN.start} style={{ width: '100%' }}>
            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s} style={{ flex: 1, minWidth: 0 }}>
                <Text weight={TEXT_WEIGHT.semiBold}>{lang.AVAILABLE_METRICS}</Text>
                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.s} align={STACK_ALIGN.center} style={{ width: '100%' }}>
                    <div style={{ flex: 1, minWidth: 160 }}>
                        <TextInputKit value={search} onChange={setSearch} placeholder={lang.SEARCH_METRICS} size='100%' />
                    </div>
                    <Button ui={BUTTON_VIEW.tertiary} iconBefore={<ChevronDoubleDown />} onClick={() => setExpanded(new Set(allGroupIds))}>{lang.EXPAND_ALL}</Button>
                    <Button ui={BUTTON_VIEW.tertiary} iconBefore={<ChevronDoubleUp />} onClick={() => setExpanded(new Set())}>{lang.COLLAPSE_ALL}</Button>
                </StackView>
                <div style={{ ...panelStyle, height: 420 }}>
                    {catalog.sections.map(section => renderNode(section, 0))}
                </div>
            </StackView>

            <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.s} style={{ flex: 1, minWidth: 0 }}>
                <Text weight={TEXT_WEIGHT.semiBold}>{`${lang.SELECTED_METRICS}: ${selected.length}`}</Text>
                <div style={{ ...panelStyle, height: 456, ...(hasError ? { borderColor: '#c4314b' } : {}) }}>
                    {selected.length === 0 && <Text view={TEXT_VIEW.secondary}>{lang.NO_METRICS_SELECTED}</Text>}
                    {selected.map((id, index) => {
                        const metric = metricIndex.get(id);
                        return (
                            <div
                                key={id}
                                draggable
                                onDragStart={() => setDragIndex(index)}
                                onDragOver={e => e.preventDefault()}
                                onDrop={() => {
                                    if (dragIndex !== null) {
                                        move(dragIndex, index);
                                    }
                                    setDragIndex(null);
                                }}
                                style={{
                                    display: 'flex',
                                    alignItems: 'center',
                                    gap: 8,
                                    padding: '4px 0',
                                    borderBottom: '1px solid rgba(128, 128, 128, 0.2)',
                                    cursor: 'grab',
                                    opacity: dragIndex === index ? 0.5 : 1,
                                }}
                            >
                                <span style={{ width: 28, textAlign: 'right' }}>{`${index + 1}.`}</span>
                                <span style={{ flex: 1, minWidth: 0 }} title={metric ? describeMetric(metric, metricIndex) : id}>
                                    {metric ? metric.breadcrumb.join(' › ') : `${id} (unavailable)`}
                                </span>
                                <Button
                                    ui={BUTTON_VIEW.textOnly}
                                    iconBefore={<ArrowUp />}
                                    tooltip={lang.MOVE_UP}
                                    accessibility={{ ariaLabel: lang.MOVE_UP }}
                                    disabled={index === 0}
                                    onClick={() => move(index, index - 1)}
                                />
                                <Button
                                    ui={BUTTON_VIEW.textOnly}
                                    iconBefore={<ArrowDown />}
                                    tooltip={lang.MOVE_DOWN}
                                    accessibility={{ ariaLabel: lang.MOVE_DOWN }}
                                    disabled={index === selected.length - 1}
                                    onClick={() => move(index, index + 1)}
                                />
                                <Button
                                    ui={BUTTON_VIEW.textOnly}
                                    iconBefore={<Close />}
                                    tooltip={lang.REMOVE}
                                    accessibility={{ ariaLabel: lang.REMOVE }}
                                    onClick={() => setLeaves([id], false)}
                                />
                            </div>
                        );
                    })}
                </div>
            </StackView>
        </StackView>
    );
};

/**
 * Copyright © Veeam Software Group GmbH.
 */

import React from 'react';
import {
    CheckboxKit,
    ComboboxKit,
    NumberInputKit,
    StackView,
    STACK_ALIGN,
    STACK_DIRECTION,
    STACK_GAP,
    Text,
    TEXT_VIEW,
    TextInputKit,
    ToggleKit,
    useGlobalLang,
} from '@veeam-vspc/shared/components';

import type { ReportBuilderLang } from 'configs/languages';

import { DAYS_OF_WEEK, ScheduleFrequency } from '../../interfaces';
import { TIME_PATTERN } from '../../helpers';
import { fieldLabelStyle } from '../../styles';

import type { DayOfWeek, ReportSchedule, TimeZoneOption } from '../../interfaces';

export interface ScheduleEditorProps {
    schedule: ReportSchedule;
    timeZones: TimeZoneOption[];
    onChange: (schedule: ReportSchedule) => void;
    showErrors: boolean;
}

interface FrequencyOption {
    value: ScheduleFrequency;
    text: string;
}

export const ScheduleEditor: React.FC<ScheduleEditorProps> = ({ schedule, timeZones, onChange, showErrors }) => {
    const lang = useGlobalLang<ReportBuilderLang>();
    const update = (patch: Partial<ReportSchedule>) => onChange({ ...schedule, ...patch });

    const frequencies: FrequencyOption[] = [
        { value: ScheduleFrequency.Hourly, text: lang.HOURLY },
        { value: ScheduleFrequency.Daily, text: lang.DAILY },
        { value: ScheduleFrequency.Weekly, text: lang.WEEKLY },
        { value: ScheduleFrequency.Monthly, text: lang.MONTHLY },
    ];

    const isHourly = schedule.frequency === ScheduleFrequency.Hourly;
    const timeInvalid = !TIME_PATTERN.test(schedule.time);
    const daysInvalid = schedule.frequency === ScheduleFrequency.Weekly && schedule.daysOfWeek.length === 0;

    const toggleDay = (day: DayOfWeek, checked: boolean) => update({
        daysOfWeek: checked
            ? DAYS_OF_WEEK.filter(d => d === day || schedule.daysOfWeek.includes(d))
            : schedule.daysOfWeek.filter(d => d !== day),
    });

    const row = (label: string, control: React.ReactNode, error?: string | false) => (
        <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
            <div style={fieldLabelStyle}><Text>{label}</Text></div>
            {control}
            {showErrors && error && <Text view={TEXT_VIEW.error}>{error}</Text>}
        </StackView>
    );

    return (
        <StackView direction={STACK_DIRECTION.column} gap={STACK_GAP.m}>
            <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m} align={STACK_ALIGN.center}>
                <ToggleKit value={schedule.enabled} onChange={enabled => update({ enabled })} showSuffix />
                <Text>{lang.ENABLE_SCHEDULE}</Text>
            </StackView>

            {row(lang.FREQUENCY, (
                <ComboboxKit<FrequencyOption, ScheduleFrequency>
                    data={frequencies}
                    value={schedule.frequency}
                    valueGetter={option => option.value}
                    textGetter={option => option.text}
                    onChange={frequency => frequency && update({ frequency })}
                    size='200px'
                />
            ))}

            {row(isHourly ? lang.MINUTE_PAST_HOUR : lang.TIME, isHourly
                ? (
                    <NumberInputKit
                        value={Number(schedule.time.slice(3)) || 0}
                        minValue={0}
                        maxValue={59}
                        onChange={minute => update({ time: `00:${String(minute ?? 0).padStart(2, '0')}` })}
                        size='200px'
                    />
                )
                : (
                    <TextInputKit
                        value={schedule.time}
                        onChange={time => update({ time })}
                        placeholder='08:00'
                        maxLength={5}
                        error={showErrors && timeInvalid}
                        size='200px'
                    />
                ), timeInvalid && lang.TIME_INVALID)}

            {schedule.frequency === ScheduleFrequency.Weekly && row(lang.DAYS_OF_WEEK, (
                <StackView direction={STACK_DIRECTION.row} gap={STACK_GAP.m}>
                    {DAYS_OF_WEEK.map(day => (
                        <CheckboxKit
                            key={day}
                            checked={schedule.daysOfWeek.includes(day)}
                            onChange={checked => toggleDay(day, checked)}
                            error={showErrors && daysInvalid}
                        >
                            {day.slice(0, 3)}
                        </CheckboxKit>
                    ))}
                </StackView>
            ), daysInvalid && lang.DAYS_REQUIRED)}

            {schedule.frequency === ScheduleFrequency.Monthly && row(lang.DAY_OF_MONTH, (
                <NumberInputKit
                    value={schedule.dayOfMonth}
                    minValue={1}
                    maxValue={31}
                    onChange={day => update({ dayOfMonth: day ?? 1 })}
                    size='200px'
                />
            ))}

            {row(lang.TIME_ZONE, (
                <ComboboxKit<TimeZoneOption, string>
                    data={timeZones}
                    value={schedule.timeZoneId}
                    valueGetter={option => option.id}
                    textGetter={option => (option.isServerTimeZone ? `${option.displayName} ${lang.VSPC_SERVER_TIME_ZONE}` : option.displayName)}
                    onChange={timeZoneId => timeZoneId && update({ timeZoneId })}
                    size='420px'
                />
            ))}
        </StackView>
    );
};

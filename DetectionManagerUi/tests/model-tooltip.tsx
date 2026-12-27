// Isolated browser checks: run Vite, then open /tests/model-tooltip.html.
// Only the ten-second dwell clock is virtual; rendering and events use real React/DOM.
import { act, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { plateModelDisplayName } from '../src/plateModelNames';
import { faceModelDisplayName } from '../src/faceModelNames';
import { modelDisplayName } from '../src/modelNames';
import otherNames from '../../HshDetectionEngin.Abstractions/Models/palm-vehicle-model-names.json';
import { MODEL_TOOLTIP_DELAY_MS, useDelayedModelTooltip } from '../src/useDelayedModelTooltip';

let root = createRoot(document.getElementById('root')!);
const result = document.getElementById('result')!;
const nativeSetTimeout = window.setTimeout.bind(window), nativeClearTimeout = window.clearTimeout.bind(window);
const pending = new Map<number, { at: number; run: () => void }>();
let now = 0, nextId = -1, checks = 0;
(globalThis as typeof globalThis & { IS_REACT_ACT_ENVIRONMENT: boolean }).IS_REACT_ACT_ENVIRONMENT = true;
window.setTimeout = ((callback: TimerHandler, delay?: number, ...args: unknown[]) => {
  if (delay !== MODEL_TOOLTIP_DELAY_MS || typeof callback !== 'function') return nativeSetTimeout(callback, delay, ...args);
  const id = nextId--;
  pending.set(id, { at: now + delay, run: () => callback(...args) });
  return id;
}) as typeof window.setTimeout;
window.clearTimeout = id => { if (!pending.delete(id!)) nativeClearTimeout(id); };
function check(ok: unknown, message: string) { if (!ok) throw new Error(message); checks++; }
function advance(milliseconds: number) {
  now += milliseconds;
  for (const [id, task] of pending) if (task.at <= now) { pending.delete(id); act(task.run); }
}
function Fixture({ faceFile, language = 'fa', capability }: { faceFile?: string; language?: 'fa' | 'en'; capability?: string }) {
  const [file, setFile] = useState(faceFile ?? 'Models/Plate/best.onnx');
  const tip = useDelayedModelTooltip(file);
  return <><select {...tip.triggerProps} value={file} onChange={event => { tip.hide(); setFile(event.target.value); }}>
    {(faceFile ? [faceFile] : ['Models/Plate/best.onnx', 'Models/Plate/chars_best_v26_int8.onnx']).map(value =>
      <option key={value} value={value}>{capability ? modelDisplayName(value, language, capability)
        : faceFile ? faceModelDisplayName(value, language) : plateModelDisplayName(value, language)}</option>)}
  </select>{tip.tooltip}</>;
}
try {
  act(() => root.render(<Fixture />));
  const select = document.querySelector('select')!;
  const tooltip = () => document.querySelector('[role="tooltip"]');
  const event = (type: string, pointerType = 'mouse') => act(() => { select.dispatchEvent(new PointerEvent(type, { bubbles: true, pointerType, relatedTarget: document.body })); });
  check(!tooltip() && !select.title && !select.hasAttribute('aria-describedby'), 'No original name may be exposed initially');
  event('pointerover'); advance(9999); check(!tooltip(), 'Must remain hidden before ten seconds');
  advance(1); check(tooltip()?.textContent?.trim() === 'best.onnx', 'Reveal only the filename at ten seconds');
  check(select.hasAttribute('aria-describedby'), 'Associate only a revealed tooltip');
  event('pointerout'); check(!tooltip(), 'Leaving hides a revealed tooltip');
  event('pointerover'); advance(5000); event('pointerout'); advance(10_000);
  check(!tooltip(), 'Leaving cancels a pending reveal');
  event('pointerover'); advance(9999); check(!tooltip(), 'Re-entry needs a fresh full ten seconds');
  advance(1); check(!!tooltip(), 'Reveal again after a fresh dwell');
  act(() => { select.value = 'Models/Plate/chars_best_v26_int8.onnx'; select.dispatchEvent(new Event('change', { bubbles: true })); });
  check(!tooltip() && select.value.endsWith('chars_best_v26_int8.onnx'), 'Changing model hides the tooltip and preserves the original value');
  for (const cancel of [() => event('pointerdown'), () => act(() => { select.dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, key: 'Escape' })); }),
    () => act(() => { window.dispatchEvent(new Event('blur')); }), () => act(() => { window.dispatchEvent(new Event('scroll')); })]) {
    event('pointerover'); advance(9999); cancel(); advance(1); check(!tooltip(), 'Interactions must cancel a pending reveal');
  }
  event('pointerover', 'touch'); advance(10_000); check(!tooltip(), 'Touch must not reveal mouse-only details');
  event('pointerover'); advance(10_000); check(tooltip()?.textContent?.trim() === 'chars_best_v26_int8.onnx', 'Show the newly selected model after its own dwell');
  event('pointerout'); event('pointerover'); act(() => root.unmount()); advance(10_000);
  check(!tooltip() && pending.size === 0, 'Unmount cancels pending timers and removes tooltip');

  for (const language of ['fa', 'en'] as const) for (const [file, fa, en] of [
    ['face_yunet_2023mar.onnx', 'چهره‌یاب', 'Face finder'],
    ['face_yunet_2023mar_int8.onnx', 'چهره‌یاب کم‌حجم', 'Face finder Compact'],
    ['face_recognition_sface_2021dec.onnx', 'شناسایی چهره', 'Face identification'],
  ]) {
    const stored = 'Models/Face/' + file;
    root = createRoot(document.getElementById('root')!);
    act(() => root.render(<Fixture faceFile={stored} language={language} />));
    const faceSelect = document.querySelector('select')!;
    check(faceSelect.selectedOptions[0].textContent === (language === 'fa' ? fa : en) && faceSelect.value === stored,
      'Face alias must be localized without changing the configured filename');
    check(!tooltip() && !faceSelect.title, 'Face original names must remain hidden initially');
    act(() => { faceSelect.dispatchEvent(new PointerEvent('pointerover', { bubbles: true, pointerType: 'mouse', relatedTarget: document.body })); });
    advance(9999); check(!tooltip(), 'Face original names must remain hidden before ten seconds');
    advance(1); check(tooltip()?.textContent?.trim() === file, 'Face tooltip must reveal only the selected filename after ten seconds');
    act(() => root.unmount()); check(!tooltip() && pending.size === 0, 'Face tooltip must close and release timers on unmount');
  }
  for (const language of ['fa', 'en'] as const) for (const [stem, name] of Object.entries(otherNames)) {
    const file = stem + '.onnx', stored = 'Models/Selected/' + file;
    root = createRoot(document.getElementById('root')!);
    act(() => root.render(<Fixture faceFile={stored} language={language} capability={name.capability} />));
    const select = document.querySelector('select')!;
    check(select.selectedOptions[0].textContent === name[language] && select.value === stored,
      'Palm/object/color aliases must preserve their original configuration values');
    check(!tooltip() && !select.title, 'Other models must have no immediate original-name tooltip');
    act(() => { select.dispatchEvent(new PointerEvent('pointerover', { bubbles: true, pointerType: 'mouse', relatedTarget: document.body })); });
    advance(9999); check(!tooltip(), 'Other original names must remain hidden before ten seconds');
    advance(1); check(tooltip()?.textContent?.trim() === file, 'Other tooltips must reveal only the filename after ten seconds');
    act(() => root.unmount()); check(!tooltip() && pending.size === 0, 'Other model controls must release their tooltips and timers');
  }
  result.textContent = `PASS: ${checks} delayed model tooltip checks`;
} catch (error) {
  result.textContent = `FAIL: ${error instanceof Error ? error.message : 'Tooltip checks failed'}`;
} finally {
  window.setTimeout = nativeSetTimeout;
  window.clearTimeout = nativeClearTimeout;
}

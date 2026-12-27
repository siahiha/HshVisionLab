import names from '../../HshDetectionEngin.Abstractions/Models/face-model-names.json';
import type { Language } from './i18n';
import { plateModelOriginalName } from './plateModelNames';

export function faceModelDisplayName(file: string, language: Language, recognitionOnly = false): string {
  const stem = plateModelOriginalName(file).replace(/\.[^.]*$/, '').toLowerCase();
  const entry = Object.entries(names).find(([name]) => name.toLowerCase() === stem)?.[1];
  if (entry) return entry[language];

  const fallback = language === 'fa'
    ? recognitionOnly ? 'مدل شناسایی چهره' : 'مدل تشخیص چهره'
    : recognitionOnly ? 'Face identification model' : 'Face detection model';
  return stem.includes('int8') ? fallback + (language === 'fa' ? ' کم‌حجم' : ' Compact') : fallback;
}

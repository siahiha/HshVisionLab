import names from '../../HshDetectionEngin.Abstractions/Models/plate-model-names.json';
import type { Language } from './i18n';

export function plateModelOriginalName(file: string): string {
  return file.split(/[?#]/)[0].replaceAll('\\', '/').split('/').at(-1) ?? '';
}

export function plateModelDisplayName(file: string, language: Language, recognitionOnly = false): string {
  const stem = file.replaceAll('\\', '/').split('/').at(-1)!.replace(/\.[^.]*$/, '').toLowerCase();
  const entry = Object.entries(names).find(([name]) => name.toLowerCase() === stem)?.[1];
  if (entry) return entry[language];

  // Keep missing/custom model names and paths out of the interface too.
  const fallback = language === 'fa'
    ? recognitionOnly ? 'نویسه‌خوان' : 'مدل پلاک'
    : recognitionOnly ? 'Character reader' : 'Plate model';
  return stem.includes('int8') ? fallback + (language === 'fa' ? ' کم‌حجم' : ' Compact') : fallback;
}

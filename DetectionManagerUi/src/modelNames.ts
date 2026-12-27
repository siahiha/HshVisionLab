import names from '../../HshDetectionEngin.Abstractions/Models/palm-vehicle-model-names.json';
import type { Language } from './i18n';
import { faceModelDisplayName } from './faceModelNames';
import { plateModelDisplayName, plateModelOriginalName } from './plateModelNames';

export const modelOriginalName = plateModelOriginalName;

export function modelDisplayName(file: string, language: Language, capability: string): string {
  const kind = capability.toLowerCase();
  if (kind === 'plate' || kind === 'platerecognition')
    return plateModelDisplayName(file, language, kind === 'platerecognition');
  if (kind === 'facedetection' || kind === 'facerecognition')
    return faceModelDisplayName(file, language, kind === 'facerecognition');

  const stem = modelOriginalName(file).replace(/\.[^.]*$/, '').toLowerCase();
  const entry = Object.entries(names).find(([name, value]) => name.toLowerCase() === stem && value.capability.toLowerCase() === kind)?.[1];
  if (entry) return entry[language];
  const fallbacks: Record<string, { fa: string; en: string }> = {
    palmdetection: { fa: 'مدل تشخیص کف دست', en: 'Palm detection model' },
    palmrecognition: { fa: 'مدل شناسایی کف دست', en: 'Palm identification model' },
    vehicledetection: { fa: 'مدل تشخیص اشیا', en: 'Object detection model' },
    vehiclecolor: { fa: 'مدل تشخیص رنگ', en: 'Color detection model' },
  };
  const fallback = fallbacks[kind]?.[language] ?? (language === 'fa' ? 'مدل' : 'Model');
  return stem.includes('int8') ? fallback + (language === 'fa' ? ' کم‌حجم' : ' Compact') : fallback;
}

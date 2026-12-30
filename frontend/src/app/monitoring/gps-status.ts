export interface GpsIssue {
  code: 'invalid'|'missing'|'stale'|'waiting'|'archive';
  deviceTime?: string|null;
  archiveDays?: number;
  reasons: string[];
  intervalSeconds: number|null;
  silenceSeconds: number;
}

export interface VehicleSignal {
  moduleState: boolean|null;
  speed: number|null;
  antiSpoof?: {startedAt:string; rejectedCount:number}|null;
  gpsIssue?: GpsIssue|null;
}

const reasons: Record<string,string> = {
  'satellites':'недостатньо супутників', 'zero-position':'нульові координати',
  'outside-ukraine':'поза межами України', 'outside-habitat':'поза заданою зоною',
  'coordinate-range':'координати поза допустимим діапазоном', 'direction':'некоректний курс',
  'speed':'некоректна швидкість', 'distance':'некоректна відстань',
  'device-time':'некоректний час пристрою', 'future-time':'час пристрою випереджає сервер',
  'anti-spoof':'активний антиспуфінг GPS'
};

export function currentAntiSpoof(v: VehicleSignal) {
  if (v.moduleState !== true) return null;
  const issue=v.gpsIssue;
  return !issue || (issue.code==='invalid' && issue.reasons.includes('anti-spoof')) ? v.antiSpoof : null;
}

export function gpsNotice(v: VehicleSignal): string|null {
  if (v.moduleState !== true) return null;
  const issue=v.gpsIssue;
  const messages: string[]=[];
  const spoof=currentAntiSpoof(v);
  if (spoof) messages.push(`Активний антиспуфінг GPS. Відхилено позицій: ${spoof.rejectedCount}`);
  const problem=reportProblem(v);
  if (problem) messages.push(problem);
  if (issue?.archiveDays && messages.length) messages.push('Архівні дані');
  return messages.join('. ') || null;
}

function reportProblem(v: VehicleSignal): string|null {
  const issue = v.gpsIssue;
  if (issue?.code === 'missing') {
    return `Не надходять GPS-пакети. Очікування: ${issue.silenceSeconds} с, інтервал: ${issue.intervalSeconds} с`;
  }
  if (issue?.code === 'waiting') return 'Очікуємо першу GPS-позицію';
  if (issue?.code === 'stale') return `Надходять застарілі GPS-позиції. Інтервал: ${issue.intervalSeconds} с`;
  if (issue?.code === 'invalid') {
    if (issue.reasons.includes('anti-spoof')) return v.antiSpoof ? null : 'Активний антиспуфінг GPS';
    const label = issue.reasons.some(r => ['satellites','zero-position','outside-ukraine','outside-habitat','coordinate-range'].includes(r))
      ? 'Недостовірні GPS-координати' : 'Відхилено GPS-позицію';
    return label + ' — ' + issue.reasons.map(r => reasons[r] ?? 'помилка даних GPS').join(', ');
  }
  return !issue && !v.antiSpoof && v.speed == null ? 'Немає достовірних даних руху' : null;
}

export function vehicleStatus(v: VehicleSignal) {
  if (v.moduleState !== true) return {color:'grey', text:v.moduleState === null ? 'Немає даних модуля' : 'Не в мережі'};
  const notice = gpsNotice(v);
  if (notice) return {color:'red', text:notice};
  if (v.gpsIssue?.code==='archive') return {color:'orange', text:'Архівні дані'};

  return (v.speed ?? 0) > 1 ? {color:'green', text:'Рухається'} : {color:'orange', text:'Стоїть'};
}

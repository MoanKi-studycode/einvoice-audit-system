import dayjs from 'dayjs';
import utc from 'dayjs/plugin/utc';
import timezone from 'dayjs/plugin/timezone';

dayjs.extend(utc);
dayjs.extend(timezone);

export const VN_TIMEZONE = 'Asia/Ho_Chi_Minh';

const vndFormatter = new Intl.NumberFormat('vi-VN', {
  style: 'currency',
  currency: 'VND',
  maximumFractionDigits: 0,
});

const numberFormatter = new Intl.NumberFormat('vi-VN', {
  maximumFractionDigits: 4,
});

export function formatCurrency(amount: number | null | undefined, currencyCode = 'VND'): string {
  if (amount === null || amount === undefined || Number.isNaN(amount)) {
    return '0 ₫';
  }

  if (currencyCode && currencyCode.toUpperCase() !== 'VND') {
    return `${numberFormatter.format(amount)} ${currencyCode.toUpperCase()}`;
  }

  return vndFormatter.format(amount);
}

export function isDomesticCurrency(currencyCode: string | null | undefined): boolean {
  return !currencyCode || currencyCode.trim().toUpperCase() === 'VND';
}

export function formatExchangeRate(rate: number | null | undefined): string {
  if (rate === null || rate === undefined || Number.isNaN(rate)) {
    return 'Không có';
  }
  return `${numberFormatter.format(rate)} ₫`;
}

export function formatNumber(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) {
    return '0';
  }
  return numberFormatter.format(value);
}

export function formatDate(dateStr: string | null | undefined): string {
  if (!dateStr) {
    return '—';
  }
  const parsed = dayjs(dateStr);
  return parsed.isValid() ? parsed.format('DD/MM/YYYY') : dateStr;
}

export function formatDateTimeVn(utcIso: string | null | undefined): string {
  if (!utcIso) {
    return '—';
  }
  const parsed = dayjs.utc(utcIso);
  return parsed.isValid() ? parsed.tz(VN_TIMEZONE).format('DD/MM/YYYY HH:mm:ss') : utcIso;
}

export function formatFileSize(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`;
  }
  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`;
  }
  return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

export function triggerBlobDownload(blob: Blob, filename: string): void {
  const url = window.URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = filename;
  document.body.appendChild(link);
  link.click();
  link.remove();
  window.URL.revokeObjectURL(url);
}

export function buildExcelExportFallbackFilename(
  direction?: 'INPUT' | 'OUTPUT',
  fromDate?: string,
  toDate?: string,
  onlyVerified?: boolean,
  format?: 'STANDARD' | 'VAT_RATE_SUMMARY' | 'LINE_ITEMS',
): string {
  const prefix =
    format === 'VAT_RATE_SUMMARY' ? 'BangKeDoiChieuThueSuat' : format === 'LINE_ITEMS' ? 'BangKeChiTietDongHang' : 'BangKeHoaDon';
  const dirPart = direction === 'INPUT' ? 'DauVao' : direction === 'OUTPUT' ? 'DauRa' : 'TatCa';
  const nowVn = dayjs().tz(VN_TIMEZONE);
  const resolvedTo = toDate ? dayjs(toDate) : nowVn;
  const resolvedFrom = fromDate ? dayjs(fromDate) : resolvedTo.subtract(11, 'month').startOf('month');
  const scopePart = onlyVerified ? 'DaXacThuc' : 'TatCaTrangThai';
  return `${prefix}_${dirPart}_${resolvedFrom.format('YYYYMMDD')}-${resolvedTo.format('YYYYMMDD')}_${scopePart}_${nowVn.format('YYYYMMDD_HHmm')}.xlsx`;
}

export function extractFilenameFromContentDisposition(
  headerValue: string | undefined,
  fallback: string,
): string {
  if (!headerValue) {
    return fallback;
  }

  const utf8Match = /filename\*=UTF-8''([^;\n]+)/i.exec(headerValue);
  if (utf8Match && utf8Match[1]) {
    try {
      return decodeURIComponent(utf8Match[1]);
    } catch {
      return utf8Match[1];
    }
  }

  const asciiMatch = /filename="?([^";\n]+)"?/i.exec(headerValue);
  if (asciiMatch && asciiMatch[1]) {
    return asciiMatch[1];
  }

  return fallback;
}

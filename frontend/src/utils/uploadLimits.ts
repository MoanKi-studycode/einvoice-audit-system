import type { UploadLimitsDto } from '../types';

export const MAX_UPLOAD_REQUEST_MB = 60;

const BYTES_PER_MB = 1024 * 1024;
const MULTIPART_BASE_OVERHEAD_BYTES = 4 * 1024;
const MULTIPART_OVERHEAD_BYTES_PER_FILE = 1024;

export const DEFAULT_UPLOAD_LIMITS: UploadLimitsDto = {
  maxFileMegabytes: 10,
  maxZipUncompressedMegabytes: 50,
  maxZipEntries: 200,
  maxBatchFiles: 500,
  maxBatchUncompressedMegabytes: 200,
  maxRequestMegabytes: MAX_UPLOAD_REQUEST_MB,
};

export interface SelectedFilesCheck {
  totalBytes: number;
  estimatedRequestBytes: number;
  oversizedFiles: string[];
  exceedsRequestLimit: boolean;
  exceedsBatchFileCount: boolean;
}

function isZipFile(fileName: string): boolean {
  return fileName.toLowerCase().endsWith('.zip');
}

export function maxMegabytesFor(fileName: string, limits: UploadLimitsDto): number {
  return isZipFile(fileName) ? limits.maxZipUncompressedMegabytes : limits.maxFileMegabytes;
}

export function checkSelectedFiles(
  files: ReadonlyArray<{ name: string; size: number }>,
  limits: UploadLimitsDto,
): SelectedFilesCheck {
  const totalBytes = files.reduce((sum, file) => sum + file.size, 0);
  const estimatedRequestBytes =
    totalBytes + MULTIPART_BASE_OVERHEAD_BYTES + files.length * MULTIPART_OVERHEAD_BYTES_PER_FILE;
  return {
    totalBytes,
    estimatedRequestBytes,
    oversizedFiles: files.filter((file) => file.size > maxMegabytesFor(file.name, limits) * BYTES_PER_MB).map((file) => file.name),
    exceedsRequestLimit: estimatedRequestBytes > limits.maxRequestMegabytes * BYTES_PER_MB,
    exceedsBatchFileCount: files.length > limits.maxBatchFiles,
  };
}

export function formatMegabytes(bytes: number): string {
  return `${(bytes / BYTES_PER_MB).toLocaleString('vi-VN', { maximumFractionDigits: 1 })} MB`;
}

export function describeUploadLimits(limits: UploadLimitsDto): string {
  return (
    `Mỗi lần tải lên tối đa ${limits.maxRequestMegabytes} MB tổng dung lượng gửi đi và ${limits.maxBatchFiles} tệp ` +
    `(kể cả tệp bên trong ZIP), tổng sau giải nén tối đa ${limits.maxBatchUncompressedMegabytes} MB. ` +
    `Mỗi tệp XML/PDF (kể cả tệp bên trong ZIP) tối đa ${limits.maxFileMegabytes} MB; mỗi gói ZIP tối đa ${limits.maxZipUncompressedMegabytes} MB sau giải nén ` +
    `và ${limits.maxZipEntries} tệp bên trong.`
  );
}

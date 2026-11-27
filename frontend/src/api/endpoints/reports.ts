import { apiClient } from '../client';
import { extractFilenameFromContentDisposition } from '../../utils/format';
import type { ReportExportQuery, ReportSummaryQuery, ReportSummaryResponse } from '../../types';
import type { DownloadedBlobFile } from './invoices';

export const reportsApi = {
  async getSummary(query: ReportSummaryQuery): Promise<ReportSummaryResponse> {
    const { data } = await apiClient.get<ReportSummaryResponse>('/reports/summary', { params: query });
    return data;
  },

  async exportExcel(query: ReportExportQuery): Promise<DownloadedBlobFile> {
    const response = await apiClient.get<Blob>('/reports/export-excel', {
      params: query,
      responseType: 'blob',
      timeout: 60_000,
    });
    const filename = extractFilenameFromContentDisposition(
      response.headers['content-disposition'] as string | undefined,
      'bang_ke_hoa_don.xlsx',
    );
    return { blob: response.data, filename };
  },
};

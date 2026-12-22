import { apiClient } from '../client';
import {
  buildExcelExportFallbackFilename,
  extractFilenameFromContentDisposition,
} from '../../utils/format';
import type {
  ReportExportQuery,
  ReportSummaryQuery,
  ReportSummaryResponse,
  TaxRiskRadarQuery,
  TaxRiskRadarResponse,
  VatEstimateQuery,
  VatEstimateResponse,
} from '../../types';
import type { DownloadedBlobFile } from './invoices';

export const reportsApi = {
  async getSummary(query: ReportSummaryQuery): Promise<ReportSummaryResponse> {
    const { data } = await apiClient.get<ReportSummaryResponse>('/reports/summary', { params: query });
    return data;
  },

  async getTaxRiskRadar(query: TaxRiskRadarQuery): Promise<TaxRiskRadarResponse> {
    const { data } = await apiClient.get<TaxRiskRadarResponse>('/reports/tax-risk-radar', { params: query });
    return data;
  },

  async getVatEstimate(query: VatEstimateQuery): Promise<VatEstimateResponse> {
    const { data } = await apiClient.get<VatEstimateResponse>('/reports/vat-estimate', { params: query });
    return data;
  },

  async exportExcel(query: ReportExportQuery): Promise<DownloadedBlobFile> {
    const response = await apiClient.get<Blob>('/reports/export-excel', {
      params: query,
      responseType: 'blob',
      timeout: 60_000,
    });
    const fallbackName = buildExcelExportFallbackFilename(
      query.direction,
      query.fromDate,
      query.toDate,
      query.onlyVerified,
      query.format,
    );
    const filename = extractFilenameFromContentDisposition(
      response.headers['content-disposition'] as string | undefined,
      fallbackName,
    );
    return { blob: response.data, filename };
  },
};

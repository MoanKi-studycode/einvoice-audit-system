import { apiClient } from '../client';
import { extractFilenameFromContentDisposition } from '../../utils/format';
import type {
  BatchUploadResponse,
  ExportZipRequest,
  InvoiceAuditHistoryDto,
  InvoiceDetailDto,
  InvoiceDirection,
  InvoiceListQuery,
  InvoiceListResponse,
  ManualKeyRequest,
  RestoreInvoiceResponse,
  SoftDeleteInvoiceRequest,
  SoftDeleteInvoiceResponse,
  UpdatePaymentConfirmationsRequest,
  UpdatePaymentConfirmationsResponse,
  UploadLimitsDto,
} from '../../types';

export interface DownloadedBlobFile {
  blob: Blob;
  filename: string;
}

export const invoicesApi = {
  async uploadLimits(): Promise<UploadLimitsDto> {
    const { data } = await apiClient.get<UploadLimitsDto>('/invoices/upload-limits', {
      _skipErrorNotification: true,
    });
    return data;
  },

  async uploadBatch(files: File[], direction: InvoiceDirection): Promise<BatchUploadResponse> {
    const formData = new FormData();
    formData.append('direction', direction);
    for (const file of files) {
      formData.append('files', file);
    }

    const { data } = await apiClient.post<BatchUploadResponse>('/invoices/upload', formData, {
      headers: { 'Content-Type': 'multipart/form-data' },
      timeout: 120_000,
    });
    return data;
  },

  async list(query: InvoiceListQuery): Promise<InvoiceListResponse> {
    const { data } = await apiClient.get<InvoiceListResponse>('/invoices', { params: query });
    return data;
  },

  async getById(id: string): Promise<InvoiceDetailDto> {
    const { data } = await apiClient.get<InvoiceDetailDto>(`/invoices/${id}`);
    return data;
  },

  async updatePaymentConfirmations(
    payload: UpdatePaymentConfirmationsRequest,
  ): Promise<UpdatePaymentConfirmationsResponse> {
    const { data } = await apiClient.put<UpdatePaymentConfirmationsResponse>(
      '/invoices/payment-confirmations',
      payload,
    );
    return data;
  },

  async getAuditHistory(id: string): Promise<InvoiceAuditHistoryDto> {
    const { data } = await apiClient.get<InvoiceAuditHistoryDto>(`/invoices/${id}/audit-history`);
    return data;
  },

  async attachXml(id: string, file: File): Promise<InvoiceDetailDto> {
    const formData = new FormData();
    formData.append('file', file);
    const { data } = await apiClient.post<InvoiceDetailDto>(`/invoices/${id}/attach-xml`, formData, {
      headers: { 'Content-Type': 'multipart/form-data' },
    });
    return data;
  },

  async updateManualKey(id: string, request: ManualKeyRequest): Promise<InvoiceDetailDto> {
    const { data } = await apiClient.patch<InvoiceDetailDto>(`/invoices/${id}/manual-key`, request);
    return data;
  },

  async retryChecks(id: string): Promise<InvoiceDetailDto> {
    const { data } = await apiClient.post<InvoiceDetailDto>(`/invoices/${id}/retry-checks`);
    return data;
  },

  async softDelete(id: string, request: SoftDeleteInvoiceRequest): Promise<SoftDeleteInvoiceResponse> {
    const { data } = await apiClient.delete<SoftDeleteInvoiceResponse>(`/invoices/${id}`, {
      data: request,
    });
    return data;
  },

  async restore(id: string): Promise<RestoreInvoiceResponse> {
    const { data } = await apiClient.post<RestoreInvoiceResponse>(`/invoices/${id}/restore`);
    return data;
  },

  async downloadFile(invoiceId: string, fileId: string, fallbackName: string): Promise<DownloadedBlobFile> {
    const response = await apiClient.get<Blob>(`/invoices/${invoiceId}/files/${fileId}/download`, {
      responseType: 'blob',
    });
    const filename = extractFilenameFromContentDisposition(
      response.headers['content-disposition'] as string | undefined,
      fallbackName,
    );
    return { blob: response.data, filename };
  },

  async exportEvidencePack(invoiceId: string): Promise<DownloadedBlobFile> {
    const response = await apiClient.get<Blob>(`/invoices/${invoiceId}/evidence-pack`, {
      responseType: 'blob',
      timeout: 120_000,
    });
    const filename = extractFilenameFromContentDisposition(
      response.headers['content-disposition'] as string | undefined,
      'ho-so-chung-cu.zip',
    );
    return { blob: response.data, filename };
  },

  async exportZip(request: ExportZipRequest): Promise<DownloadedBlobFile> {
    const response = await apiClient.post<Blob>('/invoices/export-zip', request, {
      responseType: 'blob',
      timeout: 120_000,
    });
    const filename = extractFilenameFromContentDisposition(
      response.headers['content-disposition'] as string | undefined,
      'einvoices_export.zip',
    );
    return { blob: response.data, filename };
  },
};

import { apiClient } from '../client';
import type {
  InvoiceDirection,
  ReconciliationRunResponse,
  ReconciliationSessionListItemDto,
} from '../../types';

export interface RunReconciliationParams {
  file: File;
  direction: InvoiceDirection;
  periodFrom: string;
  periodTo: string;
}

export const reconciliationApi = {
  async run(params: RunReconciliationParams): Promise<ReconciliationRunResponse> {
    const formData = new FormData();
    formData.append('file', params.file);
    formData.append('direction', params.direction);
    formData.append('periodFrom', params.periodFrom);
    formData.append('periodTo', params.periodTo);

    const { data } = await apiClient.post<ReconciliationRunResponse>('/reconciliation/run', formData, {
      headers: { 'Content-Type': 'multipart/form-data' },
      timeout: 120_000,
    });
    return data;
  },

  async listSessions(): Promise<ReconciliationSessionListItemDto[]> {
    const { data } = await apiClient.get<ReconciliationSessionListItemDto[]>('/reconciliation/sessions');
    return data;
  },

  async getSession(sessionId: string): Promise<ReconciliationRunResponse> {
    const { data } = await apiClient.get<ReconciliationRunResponse>(`/reconciliation/sessions/${sessionId}`);
    return data;
  },
};

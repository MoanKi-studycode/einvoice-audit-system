import { apiClient } from '../client';
import type {
  EmailSyncLogDetailDto,
  EmailSyncLogListResponse,
  EmailSyncRunStartedDto,
  EmailSyncStatusDto,
} from '../../types';

export const emailSyncApi = {
  async status(): Promise<EmailSyncStatusDto> {
    const { data } = await apiClient.get<EmailSyncStatusDto>('/email-sync/status');
    return data;
  },

  async run(): Promise<EmailSyncRunStartedDto> {
    const { data } = await apiClient.post<EmailSyncRunStartedDto>('/email-sync/run');
    return data;
  },

  async logs(page: number, pageSize: number): Promise<EmailSyncLogListResponse> {
    const { data } = await apiClient.get<EmailSyncLogListResponse>('/email-sync/logs', {
      params: { page, pageSize },
    });
    return data;
  },

  async log(id: string): Promise<EmailSyncLogDetailDto> {
    const { data } = await apiClient.get<EmailSyncLogDetailDto>(`/email-sync/logs/${id}`);
    return data;
  },
};

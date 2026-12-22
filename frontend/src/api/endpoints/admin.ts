import { apiClient } from '../client';
import type {
  AuditLogListQuery,
  AuditLogListResponse,
  CompanyProfileDto,
  CreateUserRequest,
  DeleteUserRequest,
  EmailSyncConfigDto,
  EmailSyncConnectionTestResult,
  RiskThresholdsDto,
  TestEmailSyncConnectionRequest,
  UpdateCompanyRequest,
  UpdateEmailSyncConfigRequest,
  UpdateUserRequest,
  UserDto,
} from '../../types';

export const adminApi = {
  async getCompany(): Promise<CompanyProfileDto> {
    const { data } = await apiClient.get<CompanyProfileDto>('/admin/company');
    return data;
  },

  async updateCompany(payload: UpdateCompanyRequest): Promise<CompanyProfileDto> {
    const { data } = await apiClient.put<CompanyProfileDto>('/admin/company', payload);
    return data;
  },

  async getRiskThresholds(): Promise<RiskThresholdsDto> {
    const { data } = await apiClient.get<RiskThresholdsDto>('/admin/risk-thresholds');
    return data;
  },

  async updateRiskThresholds(payload: RiskThresholdsDto): Promise<RiskThresholdsDto> {
    const { data } = await apiClient.put<RiskThresholdsDto>('/admin/risk-thresholds', payload);
    return data;
  },

  async getEmailSync(): Promise<EmailSyncConfigDto> {
    const { data } = await apiClient.get<EmailSyncConfigDto>('/admin/email-sync');
    return data;
  },

  async updateEmailSync(payload: UpdateEmailSyncConfigRequest): Promise<EmailSyncConfigDto> {
    const { data } = await apiClient.put<EmailSyncConfigDto>('/admin/email-sync', payload);
    return data;
  },

  async deleteEmailSync(): Promise<void> {
    await apiClient.delete('/admin/email-sync');
  },

  async testEmailSync(payload: TestEmailSyncConnectionRequest): Promise<EmailSyncConnectionTestResult> {
    const { data } = await apiClient.post<EmailSyncConnectionTestResult>('/admin/email-sync/test-connection', payload);
    return data;
  },

  async listUsers(): Promise<UserDto[]> {
    const { data } = await apiClient.get<UserDto[]>('/admin/users');
    return data;
  },

  async createUser(payload: CreateUserRequest): Promise<UserDto> {
    const { data } = await apiClient.post<UserDto>('/admin/users', payload);
    return data;
  },

  async updateUser(id: string, payload: UpdateUserRequest): Promise<UserDto> {
    const { data } = await apiClient.patch<UserDto>(`/admin/users/${id}`, payload);
    return data;
  },

  async deleteUser(id: string, payload: DeleteUserRequest): Promise<void> {
    await apiClient.delete(`/admin/users/${id}`, { data: payload });
  },

  async listAuditLogs(query: AuditLogListQuery): Promise<AuditLogListResponse> {
    const { data } = await apiClient.get<AuditLogListResponse>('/admin/audit-logs', { params: query });
    return data;
  },
};

export type UserRole = 'ADMIN' | 'ACCOUNTANT' | 'OWNER';

export type PaymentMethodKind = 'UNKNOWN' | 'CASH' | 'NON_CASH' | 'MIXED';

export type InvoiceDirection = 'INPUT' | 'OUTPUT';

export type LifecycleStatus = 'ORIGINAL' | 'REPLACED' | 'ADJUSTED' | 'CANCELLED';

export type AuditStatus = 'VERIFIED' | 'PENDING_XML' | 'WARNING' | 'INVALID' | 'MANUAL_REVIEW';

export type AuditCheckCode =
  | 'SIGNATURE'
  | 'SIGNING_TIME'
  | 'CA_CHAIN'
  | 'MATH'
  | 'TAX_CODE'
  | 'PDF_CROSSCHECK';

export type AuditCheckStatus = 'PASS' | 'WARNING' | 'FAIL' | 'UNVERIFIED_EXTERNAL';

export type InvoiceFileType = 'XML' | 'PDF';

export type ReconciliationSourceFormat = 'GDT_EXCEL' | 'GDT_ZIP_XML';

export type CertExpirySeverity = 'EXPIRED' | 'CRITICAL' | 'HIGH' | 'MEDIUM';

export interface UploadLimitsDto {
  maxFileMegabytes: number;
  maxZipUncompressedMegabytes: number;
  maxZipEntries: number;
  maxBatchFiles: number;
  maxBatchUncompressedMegabytes: number;
  maxRequestMegabytes: number;
}

export interface ProblemDetails {
  type: string;
  title: string;
  status: number;
  detail: string;
  errorCode: string;
  errors?: Record<string, string[]>;
}

export interface LoginRequest {
  email: string;
  password: string;
}

export interface AuthenticatedUserDto {
  id: string;
  fullName: string;
  role: UserRole;
}

export interface LoginResponse {
  accessToken: string;
  expiresIn: number;
  user: AuthenticatedUserDto;
}

export interface RefreshResponse {
  accessToken: string;
  expiresIn: number;
}

export interface CurrentUserMeDto {
  userId: string;
  companyId: string;
  email: string;
  role: UserRole;
}

export interface ProcessedFileItemDto {
  filename: string;
  outcome: string;
  invoiceId: string;
  auditStatus: AuditStatus;
  warnings: string[];
}

export interface SkippedDuplicateItemDto {
  filename: string;
  outcome: string;
  invoiceId: string;
  sha256Hash: string;
}

export interface RejectedFileItemDto {
  filename: string;
  errorCode: string;
  reason: string;
}

export interface BatchUploadResponse {
  totalFilesReceived: number;
  processed: ProcessedFileItemDto[];
  skippedDuplicates: SkippedDuplicateItemDto[];
  rejected: RejectedFileItemDto[];
}

export interface InvoiceListQuery {
  direction?: InvoiceDirection;
  status?: AuditStatus;
  fromDate?: string;
  toDate?: string;
  search?: string;
  page?: number;
  pageSize?: number;
  includeDeleted?: boolean;
}

export interface InvoiceListItemDto {
  id: string;
  direction: InvoiceDirection;
  invoiceType: string | null;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  signingTime: string | null;
  mccqt: string | null;
  lookupCode: string | null;
  sellerTaxCode: string;
  sellerName: string;
  buyerTaxCode: string | null;
  buyerName: string | null;
  currencyCode: string;
  exchangeRate: number | null;
  totalBeforeTax: number;
  totalDiscount: number;
  totalVat: number;
  totalAmount: number;
  totalAmountVnd: number | null;
  lifecycleStatus: LifecycleStatus;
  auditStatus: AuditStatus;
  hasXml: boolean;
  hasPdf: boolean;
  createdAt: string;
  isDeleted?: boolean;
  deletedReason?: string | null;
  deletedAt?: string | null;
}

export interface InvoiceListResponse {
  items: InvoiceListItemDto[];
  totalCount: number;
  totalAmountSum: number;
  page: number;
  pageSize: number;
  unconvertedInvoiceCount: number;
}

export interface InvoiceItemDto {
  id: string;
  lineNo: number;
  itemCode: string | null;
  itemName: string;
  unit: string | null;
  quantity: number;
  unitPrice: number;
  discountAmount: number;
  vatRate: string | null;
  vatAmount: number;
  lineTotal: number;
}

export interface InvoiceFileDto {
  id: string;
  fileType: InvoiceFileType;
  originalFilename: string;
  sha256Hash: string;
  fileSizeBytes: number;
  uploadedBy: string;
  uploadedAt: string;
}

export interface AuditCheckDto {
  id: string;
  checkCode: AuditCheckCode;
  status: AuditCheckStatus;
  message: string;
  detailsJson: string | null;
  checkedAt: string;
}

export interface AuditHistoryCheckDto {
  id: string;
  runNo: number;
  checkCode: AuditCheckCode;
  status: AuditCheckStatus;
  message: string;
  detailsJson: string | null;
  checkedAt: string;
  isCurrent: boolean;
  supersededAt: string | null;
}

export interface AuditRunDto {
  runNo: number;
  checkedAt: string;
  containsCurrentChecks: boolean;
  checks: AuditHistoryCheckDto[];
}

export interface InvoiceAuditHistoryDto {
  invoiceId: string;
  runs: AuditRunDto[];
}

export interface InvoiceDetailDto {
  id: string;
  companyId: string;
  direction: InvoiceDirection;
  invoiceType: string | null;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  signingTime: string | null;
  mccqt: string | null;
  lookupCode: string | null;
  sellerTaxCode: string;
  sellerName: string;
  sellerAddress: string | null;
  sellerBankAccount: string | null;
  buyerTaxCode: string | null;
  buyerName: string | null;
  buyerAddress: string | null;
  currencyCode: string;
  exchangeRate: number | null;
  paymentMethod: string | null;
  paymentMethodKind: PaymentMethodKind;
  totalBeforeTax: number;
  totalDiscount: number;
  totalVat: number;
  totalAmount: number;
  totalBeforeTaxVnd: number | null;
  totalDiscountVnd: number | null;
  totalVatVnd: number | null;
  totalAmountVnd: number | null;
  lifecycleStatus: LifecycleStatus;
  relatedInvoiceRef: string | null;
  auditStatus: AuditStatus;
  lookupPortalHint: string | null;
  createdAt: string;
  updatedAt: string;
  items: InvoiceItemDto[];
  files: InvoiceFileDto[];
  auditChecks: AuditCheckDto[];
  paymentConfirmation: PaymentConfirmationDto | null;
}

export interface ManualKeyRequest {
  sellerTaxCode: string;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  totalAmount: number;
  sellerName?: string | null;
  lookupCode?: string | null;
}

export interface SoftDeleteInvoiceRequest {
  reason: string;
}

export interface SoftDeleteInvoiceResponse {
  id: string;
  isDeleted: boolean;
  deletedReason: string;
  deletedAt: string;
}

export interface RestoreInvoiceResponse {
  id: string;
  isDeleted: boolean;
  restoredAt: string;
}

export interface ExportZipRequest {
  invoiceIds: string[];
}

export interface ReconciliationSummaryDto {
  gdtTotalCount: number;
  internalTotalCount: number;
  matchedCount: number;
  missingInInternalCount: number;
  missingOrMismatchInGdtCount: number;
}

export interface ReconciliationMatchedItemDto {
  internalInvoiceId: string;
  sellerTaxCode: string;
  sellerName: string;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  internalTotalAmount: number;
  gdtTotalAmount: number;
  auditStatus: AuditStatus;
}

export interface ReconciliationMissingInternalItemDto {
  sellerTaxCode: string;
  sellerName: string | null;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string | null;
  gdtTotalBeforeTax: number;
  gdtTotalVat: number;
  gdtTotalAmount: number;
  gdtStatus: string | null;
  mccqt: string | null;
}

export interface ReconciliationMismatchItemDto {
  internalInvoiceId: string;
  sellerTaxCode: string;
  sellerName: string;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  internalTotalAmount: number;
  gdtTotalAmount: number | null;
  reasonCode: string;
  reasonMessage: string;
  auditStatus: AuditStatus;
  gdtStatus?: string | null;
}

export interface ReconciliationRunResponse {
  sessionId: string;
  sourceFormat: ReconciliationSourceFormat;
  direction: InvoiceDirection;
  periodFrom: string;
  periodTo: string;
  createdAt: string;
  summary: ReconciliationSummaryDto;
  matched: ReconciliationMatchedItemDto[];
  missingInInternal: ReconciliationMissingInternalItemDto[];
  missingOrMismatchInGdt: ReconciliationMismatchItemDto[];
}

export interface ReconciliationSessionListItemDto {
  id: string;
  sourceFormat: ReconciliationSourceFormat;
  direction: InvoiceDirection;
  periodFrom: string;
  periodTo: string;
  summary: ReconciliationSummaryDto;
  createdAt: string;
}

export interface ReportSummaryQuery {
  direction?: InvoiceDirection;
  fromDate?: string;
  toDate?: string;
}

export type RiskSeverity = 'HIGH' | 'MEDIUM' | 'INFO';

export type RiskRuleCode =
  | 'TAX_CASHLESS_SINGLE'
  | 'TAX_SPLIT_INVOICE_DAY'
  | 'TAX_LATE_SIGNING'
  | 'TAX_POST_2025_CANCELLED'
  | 'ANOMALY_PRICE_SPIKE'
  | 'ANOMALY_VENDOR_BEHAVIOR'
  | 'ANOMALY_NUMBER_GAP';

export type UnevaluatedReason = 'AMOUNT_NOT_CONVERTED' | 'SIGNING_TIME_UNAVAILABLE' | 'PRICE_NOT_STABLE';

export type WorkingWeek = 'MON_FRI' | 'MON_SAT';

export interface TaxRiskRadarQuery {
  direction?: InvoiceDirection;
  fromDate?: string;
  toDate?: string;
  severity?: RiskSeverity;
  ruleCode?: RiskRuleCode;
  includeInputNumberGaps?: boolean;
  page?: number;
  pageSize?: number;
}

export interface RiskInvoiceDto {
  id: string;
  direction: InvoiceDirection;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  sellerTaxCode: string;
  sellerName: string;
  totalAmountVnd: number | null;
  lifecycleStatus: LifecycleStatus;
  auditStatus: AuditStatus;
}

export interface NumberRangeDto {
  from: number;
  to: number;
  count: number;
}

export interface LegalBasisDto {
  document: string;
  provision: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  sourceUrl: string;
}

export interface RiskFindingDto {
  key: string;
  ruleCode: RiskRuleCode;
  severity: RiskSeverity;
  message: string;
  invoices: RiskInvoiceDto[];
  metrics: Record<string, string>;
  numberRanges: NumberRangeDto[];
  legalBases: LegalBasisDto[];
}

export interface TaxRiskKpiDto {
  totalFindings: number;
  reviewAmountVnd: number;
  signingAndCashlessCount: number;
  splitGroupCount: number;
}

export interface UnevaluatedInvoicesDto {
  reason: UnevaluatedReason;
  invoiceCount: number;
}

export interface RiskThresholdsDto {
  cashlessThresholdVnd: number;
  workingWeek: WorkingWeek;
  publicHolidays: string[];
  replacedAdjustedRatioThresholdPct: number;
  officeHoursStart: string;
  officeHoursEnd: string;
  offHoursRatioThresholdPct: number;
}

export interface TaxRiskRadarResponse {
  fromDate: string;
  toDate: string;
  kpis: TaxRiskKpiDto;
  items: RiskFindingDto[];
  totalCount: number;
  page: number;
  pageSize: number;
  unevaluated: UnevaluatedInvoicesDto[];
  priceSpikeThresholdPct: number;
  thresholds: RiskThresholdsDto;
}

export type ReportExportFormat = 'STANDARD' | 'VAT_RATE_SUMMARY' | 'LINE_ITEMS';

export interface ReportExportQuery {
  direction?: InvoiceDirection;
  fromDate?: string;
  toDate?: string;
  onlyVerified?: boolean;
  format?: ReportExportFormat;
}

export interface StatusBreakdownDto {
  status: AuditStatus;
  count: number;
  totalAmount: number;
}

export interface MonthlyTrendPointDto {
  month: string;
  invoiceCount: number;
  totalBeforeTax: number;
  totalVat: number;
  totalAmount: number;
}

export interface TopPartnerDto {
  partnerTaxCode: string;
  partnerName: string;
  invoiceCount: number;
  totalAmount: number;
}

export interface PriceAnomalyDto {
  invoiceId: string;
  invoiceNumber: string;
  serialCode: string;
  issueDate: string;
  sellerTaxCode: string;
  sellerName: string;
  itemName: string;
  currentUnitPrice: number;
  baselineMedianPrice: number;
  spikePercent: number;
}

export interface ExpiringCertAlertDto {
  certificateThumbprint: string;
  certificateSerialNumber: string;
  subject: string;
  commonName: string | null;
  notAfterUtc: string;
  daysRemaining: number;
  alertThresholdDays: number;
  severity: CertExpirySeverity;
}

export interface ReportSummaryResponse {
  fromDate: string;
  toDate: string;
  direction: InvoiceDirection | null;
  totalInvoices: number;
  totalBeforeTax: number;
  totalVat: number;
  totalAmount: number;
  unconvertedInvoiceCount: number;
  totalsByStatus: StatusBreakdownDto[];
  monthlyTrend: MonthlyTrendPointDto[];
  topPartners: TopPartnerDto[];
  priceAnomalies: PriceAnomalyDto[];
  expiringCertAlerts: ExpiringCertAlertDto[];
}

export type VatMethod = 'DEDUCTION' | 'DIRECT';

export interface CompanySettingsDto {
  roundingTolerance: number;
  priceSpikeThresholdPct: number;
  certExpiryAlertDays: number[];
  maskSensitiveFieldsForOwner: boolean;
  vatMethod?: VatMethod | null;
  vatMethodConfigured?: boolean;
}

export type PaymentConfirmationStatus = 'UNVERIFIED' | 'CONFIRMED_NON_CASH' | 'CONFIRMED_CASH';

export interface PaymentConfirmationDto {
  status: PaymentConfirmationStatus;
  reference: string | null;
  paymentDate: string | null;
  note: string | null;
  confirmedBy: string | null;
  confirmedByName: string | null;
  confirmedAt: string | null;
}

export interface UpdatePaymentConfirmationsRequest {
  invoiceIds: string[];
  status: PaymentConfirmationStatus;
  reference: string | null;
  paymentDate: string | null;
  note: string | null;
}

export interface UpdatePaymentConfirmationsResponse {
  invoiceIds: string[];
  status: PaymentConfirmationStatus;
  changedCount: number;
}

export interface CompanyProfileDto {
  id: string;
  name: string;
  taxCode: string;
  legacyTaxCode: string | null;
  address: string | null;
  settings: CompanySettingsDto;
  createdAt: string;
  updatedAt: string;
}

export interface UpdateCompanyRequest {
  name: string;
  taxCode: string;
  legacyTaxCode: string | null;
  address: string | null;
  settings: CompanySettingsDto;
}

export interface UserDto {
  id: string;
  companyId: string;
  email: string;
  fullName: string;
  role: UserRole;
  isActive: boolean;
  createdAt: string;
}

export interface CreateUserRequest {
  email: string;
  password: string;
  fullName: string;
  role: UserRole;
}

export interface DeleteUserRequest {
  reason: string;
}

export interface UpdateUserRequest {
  fullName?: string | null;
  role?: UserRole | null;
  isActive?: boolean | null;
  password?: string | null;
}

export interface AuditLogDto {
  id: number;
  companyId: string;
  userId: string | null;
  userEmail: string | null;
  action: string;
  entityType: string;
  entityId: string | null;
  payloadJson: string | null;
  ipAddress: string | null;
  createdAt: string;
}

export interface AuditLogListQuery {
  action?: string;
  userId?: string;
  fromDate?: string;
  toDate?: string;
  page?: number;
  pageSize?: number;
}

export interface AuditLogListResponse {
  items: AuditLogDto[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export type VatPeriodType = 'MONTH' | 'QUARTER' | 'YEAR';

export type VatEstimateGroup =
  | 'OUTPUT'
  | 'OUTPUT_EXCLUDED'
  | 'ELIGIBLE'
  | 'CONFIRMED'
  | 'PENDING'
  | 'EXCLUDED'
  | 'UNEVALUATED';

export type VatEstimateReason =
  | 'OUTPUT'
  | 'INVALID'
  | 'BELOW_THRESHOLD'
  | 'SINGLE_OVER_THRESHOLD'
  | 'SAME_DAY_GROUP'
  | 'CASH_CONFIRMED'
  | 'PENDING_XML'
  | 'MANUAL_REVIEW'
  | 'AMOUNT_NOT_CONVERTED'
  | 'BEFORE_DECREE_181';

export interface VatEstimateQuery {
  year: number;
  periodType: VatPeriodType;
  period?: number;
  vatCarriedForwardVnd?: number;
  group?: VatEstimateGroup;
  page?: number;
  pageSize?: number;
}

export interface VatEstimateGroupDto {
  group: VatEstimateGroup;
  count: number;
  vatVnd: number;
  amountVnd: number;
}

export interface VatEstimateReasonCountDto {
  group: VatEstimateGroup;
  reason: VatEstimateReason;
  direction: InvoiceDirection;
  count: number;
}

export interface VatEstimateInvoiceDto {
  id: string;
  direction: InvoiceDirection;
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  issueDate: string;
  partnerName: string | null;
  partnerTaxCode: string | null;
  totalAmountVnd: number | null;
  totalVatVnd: number | null;
  auditStatus: AuditStatus;
  paymentMethod: string | null;
  paymentConfirmationStatus: PaymentConfirmationStatus;
  group: VatEstimateGroup;
  reason: VatEstimateReason;
}

export interface VatEstimateResponse {
  year: number;
  periodType: VatPeriodType;
  period: number | null;
  fromDate: string;
  toDate: string;
  vatMethod: VatMethod;
  vatMethodConfigured: boolean;
  applicable: boolean;
  cashlessThresholdVnd: number;
  outputVatVnd: number;
  eligibleVatVnd: number;
  confirmedVatVnd: number;
  pendingVatVnd: number;
  excludedVatVnd: number;
  carriedForwardVnd: number;
  deductibleVatVnd: number | null;
  differenceVnd: number | null;
  payableVnd: number | null;
  creditCarriedForwardVnd: number | null;
  scenarioDifferenceVnd: number | null;
  scenarioPayableVnd: number | null;
  scenarioCreditCarriedForwardVnd: number | null;
  warningInvoiceCount: number;
  groups: VatEstimateGroupDto[];
  reasonCounts: VatEstimateReasonCountDto[];
  selectedGroup: VatEstimateGroup;
  items: VatEstimateInvoiceDto[];
  totalCount: number;
  page: number;
  pageSize: number;
  disclaimer: string;
  dashboardNote: string;
  notApplicableReason: string | null;
  limitations: string[];
  legalBases: LegalBasisDto[];
}

export type CredentialStoreIssue = 'KEY_MISSING' | 'KEY_INVALID';

export interface EmailSyncConfigDto {
  configured: boolean;
  credentialStoreReady: boolean;
  credentialStoreIssue: CredentialStoreIssue | null;
  host: string | null;
  port: number;
  username: string | null;
  hasPassword: boolean;
  passwordNeedsReentry: boolean;
  folder: string;
  syncFromDate: string | null;
  intervalMinutes: number;
  isEnabled: boolean;
  updatedAt: string | null;
}

export interface UpdateEmailSyncConfigRequest {
  host: string;
  port: number;
  username: string;
  password: string | null;
  folder: string;
  syncFromDate: string;
  intervalMinutes: number;
  isEnabled: boolean;
}

export interface TestEmailSyncConnectionRequest {
  host: string;
  port: number;
  username: string;
  password: string | null;
  folder: string;
}

export interface EmailSyncConnectionTestResult {
  success: boolean;
  errorCode: string | null;
  messageCount: number | null;
}

export type EmailSyncTrigger = 'SCHEDULED' | 'MANUAL';

export type EmailSyncRunStatus = 'QUEUED' | 'RUNNING' | 'SUCCEEDED' | 'PARTIAL' | 'FAILED' | 'INTERRUPTED';

export type EmailSyncMessageStatus = 'IMPORTED' | 'DUPLICATE' | 'NO_ATTACHMENTS' | 'REJECTED' | 'TOO_LARGE' | 'FAILED';

export type EmailSyncBlockedReason =
  | 'NOT_CONFIGURED'
  | 'CREDENTIAL_KEY_NOT_READY'
  | 'PASSWORD_REENTRY_REQUIRED'
  | 'PAUSED_AFTER_AUTH_FAILURE';

export type EmailSyncFileOutcome = 'IMPORTED' | 'DUPLICATE' | 'REJECTED';

export interface EmailSyncRunStartedDto {
  logId: string;
  status: EmailSyncRunStatus;
}

export interface EmailSyncLogDto {
  id: string;
  trigger: EmailSyncTrigger;
  status: EmailSyncRunStatus;
  startedAt: string;
  finishedAt: string | null;
  messagesScanned: number;
  filesImported: number;
  filesDuplicate: number;
  filesRejected: number;
  filesIgnored: number;
  messagesFailed: number;
  messagesWithoutAttachments: number;
  errorCode: string | null;
  requestedByName: string | null;
}

export interface EmailSyncStatusDto {
  configured: boolean;
  isEnabled: boolean;
  schedulerEnabled: boolean;
  intervalMinutes: number;
  mailbox: string | null;
  blockedReason: EmailSyncBlockedReason | null;
  lastRun: EmailSyncLogDto | null;
}

export interface EmailSyncLogListResponse {
  items: EmailSyncLogDto[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export interface EmailSyncFileResultDto {
  fileName: string;
  outcome: EmailSyncFileOutcome;
  errorCode: string | null;
  invoiceId: string | null;
}

export interface EmailSyncMessageDto {
  id: string;
  uid: number;
  sender: string | null;
  subject: string | null;
  sentAt: string | null;
  sizeBytes: number;
  status: EmailSyncMessageStatus;
  attempts: number;
  errorCode: string | null;
  filesImported: number;
  filesDuplicate: number;
  filesRejected: number;
  filesIgnored: number;
  files: EmailSyncFileResultDto[];
}

export interface EmailSyncLogDetailDto {
  log: EmailSyncLogDto;
  messages: EmailSyncMessageDto[];
}

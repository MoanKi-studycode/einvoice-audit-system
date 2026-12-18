import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  CheckCircleOutlined,
  CloudUploadOutlined,
  DeleteOutlined,
  ExclamationCircleOutlined,
  InboxOutlined,
  StopOutlined,
} from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  Radio,
  Row,
  Space,
  Statistic,
  Tabs,
  Upload,
  message,
} from 'antd';
import type { UploadFile } from 'antd/es/upload';
import { invoicesApi } from '../../api/endpoints/invoices';
import type {
  BatchUploadResponse,
  InvoiceDirection,
} from '../../types';
import {
  DEFAULT_UPLOAD_LIMITS,
  checkSelectedFiles,
  describeUploadLimits,
  formatMegabytes,
} from '../../utils/uploadLimits';
import { DuplicateFilesTable, ProcessedFilesTable, RejectedFilesTable } from './UploadResultTables';

const { Dragger } = Upload;

export function UploadDropzonePage() {
  const queryClient = useQueryClient();
  const [direction, setDirection] = useState<InvoiceDirection>('INPUT');
  const [fileList, setFileList] = useState<UploadFile[]>([]);
  const [result, setResult] = useState<BatchUploadResponse | null>(null);

  const limitsQuery = useQuery({
    queryKey: ['upload-limits'],
    queryFn: () => invoicesApi.uploadLimits(),
    staleTime: Infinity,
    retry: false,
  });
  const limits = limitsQuery.data ?? DEFAULT_UPLOAD_LIMITS;

  const selection = useMemo(
    () =>
      checkSelectedFiles(
        fileList.map((file) => ({ name: file.name, size: file.size ?? file.originFileObj?.size ?? 0 })),
        limits,
      ),
    [fileList, limits],
  );

  const selectionProblems: string[] = [];
  if (selection.exceedsRequestLimit) {
    selectionProblems.push(
      `Tổng dung lượng đã chọn (${formatMegabytes(selection.totalBytes)}, kể cả phần thông tin kèm theo khi gửi) vượt quá ${limits.maxRequestMegabytes} MB cho một lần tải lên. Vui lòng bỏ bớt tệp và chia thành nhiều lần tải lên.`,
    );
  }
  if (selection.exceedsBatchFileCount) {
    selectionProblems.push(
      `Đã chọn ${fileList.length} tệp, vượt quá ${limits.maxBatchFiles} tệp cho một lần tải lên. Vui lòng chia thành nhiều lần tải lên.`,
    );
  }
  if (selection.oversizedFiles.length > 0) {
    selectionProblems.push(
      `Các tệp vượt quá dung lượng cho phép (XML/PDF: ${limits.maxFileMegabytes} MB; ZIP: ${limits.maxZipUncompressedMegabytes} MB): ${selection.oversizedFiles.join(', ')}. Vui lòng bỏ các tệp này khỏi danh sách.`,
    );
  }
  const selectionBlocked = selectionProblems.length > 0;

  const uploadMutation = useMutation({
    mutationFn: async () => {
      const rawFiles = fileList
        .map((f) => f.originFileObj)
        .filter((f): f is NonNullable<UploadFile['originFileObj']> => Boolean(f));
      if (rawFiles.length === 0) {
        throw new Error('Vui lòng chọn ít nhất một tệp (.xml, .pdf hoặc .zip).');
      }
      if (selectionBlocked) {
        throw new Error(selectionProblems.join(' '));
      }
      return invoicesApi.uploadBatch(rawFiles, direction);
    },
    onSuccess: (data) => {
      setResult(data);
      setFileList([]);
      void queryClient.invalidateQueries({ queryKey: ['invoices'] });
      void queryClient.invalidateQueries({ queryKey: ['reports-summary'] });
      message.success(`Đã xử lý ${data.totalFilesReceived} tệp tải lên.`);
    },
  });

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Card
        title="Tải lên & Kiểm tra Hóa đơn Điện tử (.xml, .pdf, .zip)"
        extra={
          <Radio.Group
            value={direction}
            onChange={(e) => setDirection(e.target.value as InvoiceDirection)}
            optionType="button"
            buttonStyle="solid"
          >
            <Radio.Button value="INPUT">Hóa đơn Đầu vào</Radio.Button>
            <Radio.Button value="OUTPUT">Hóa đơn Đầu ra</Radio.Button>
          </Radio.Group>
        }
      >
        <Space direction="vertical" size="middle" style={{ width: '100%' }}>
          <Alert
            type="info"
            showIcon
            message="Hệ thống tự động kiểm tra tính an toàn của tệp, giải nén tệp ZIP, ghép cặp hóa đơn PDF với XML và thực hiện đầy đủ các bước kiểm tra (Chữ ký số, Thời điểm ký, Chứng thư số, Công thức thuế, Trạng thái MST đối tác)."
          />

          <Dragger
            multiple
            accept=".xml,.pdf,.zip"
            fileList={fileList}
            beforeUpload={() => false}
            onChange={({ fileList: nextList }) => setFileList(nextList)}
            onRemove={(file) => {
              setFileList((prev) => prev.filter((item) => item.uid !== file.uid));
            }}
          >
            <p className="ant-upload-drag-icon">
              <InboxOutlined />
            </p>
            <p className="ant-upload-text">Kéo thả tệp .xml, .pdf, .zip vào đây hoặc nhấn để chọn tệp</p>
            <p className="ant-upload-hint">{describeUploadLimits(limits)}</p>
          </Dragger>

          {fileList.length > 0 && (
            <Alert
              type={selectionBlocked ? 'error' : 'success'}
              showIcon
              message={`Đã chọn ${fileList.length}/${limits.maxBatchFiles} tệp, tổng ${formatMegabytes(selection.totalBytes)}/${limits.maxRequestMegabytes} MB.`}
              description={
                selectionBlocked ? (
                  <ul style={{ margin: 0, paddingLeft: 18 }}>
                    {selectionProblems.map((problem) => (
                      <li key={problem}>{problem}</li>
                    ))}
                  </ul>
                ) : undefined
              }
            />
          )}

          <Space>
            <Button
              type="primary"
              icon={<CloudUploadOutlined />}
              size="large"
              disabled={fileList.length === 0 || selectionBlocked}
              loading={uploadMutation.isPending}
              onClick={() => uploadMutation.mutate()}
            >
              Tải lên &amp; Kiểm tra ({fileList.length} tệp)
            </Button>
            {fileList.length > 0 && (
              <Button
                icon={<DeleteOutlined />}
                size="large"
                disabled={uploadMutation.isPending}
                onClick={() => setFileList([])}
              >
                Xóa danh sách chọn
              </Button>
            )}
          </Space>
        </Space>
      </Card>

      {result && (
        <Card title="Kết quả xử lý theo lô">
          <Space direction="vertical" size="middle" style={{ width: '100%' }}>
            <Row gutter={16}>
              <Col xs={12} sm={6}>
                <Statistic title="Tổng tệp tiếp nhận" value={result.totalFilesReceived} />
              </Col>
              <Col xs={12} sm={6}>
                <Statistic
                  title="Đã xử lý / Ghép cặp"
                  value={result.processed.length}
                  valueStyle={{ color: '#3f8600' }}
                  prefix={<CheckCircleOutlined />}
                />
              </Col>
              <Col xs={12} sm={6}>
                <Statistic
                  title="Trùng lặp (Bỏ qua)"
                  value={result.skippedDuplicates.length}
                  valueStyle={{ color: '#d48806' }}
                  prefix={<ExclamationCircleOutlined />}
                />
              </Col>
              <Col xs={12} sm={6}>
                <Statistic
                  title="Bị từ chối"
                  value={result.rejected.length}
                  valueStyle={{ color: '#cf1322' }}
                  prefix={<StopOutlined />}
                />
              </Col>
            </Row>

            <Tabs
              defaultActiveKey="processed"
              items={[
                {
                  key: 'processed',
                  label: `Đã xử lý (${result.processed.length})`,
                  children: (
                    <ProcessedFilesTable rows={result.processed} />
                  ),
                },
                {
                  key: 'duplicates',
                  label: `Trùng lặp (${result.skippedDuplicates.length})`,
                  children: (
                    <DuplicateFilesTable rows={result.skippedDuplicates} />
                  ),
                },
                {
                  key: 'rejected',
                  label: `Bị từ chối (${result.rejected.length})`,
                  children: (
                    <RejectedFilesTable rows={result.rejected} />
                  ),
                },
              ]}
            />
          </Space>
        </Card>
      )}
    </Space>
  );
}

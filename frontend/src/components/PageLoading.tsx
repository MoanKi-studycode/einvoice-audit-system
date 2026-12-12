import { Flex, Spin } from 'antd';

export function PageLoading() {
  return (
    <Flex align="center" justify="center" style={{ minHeight: 320 }}>
      <Spin size="large" tip="Đang tải trang...">
        <div style={{ width: 160, height: 80 }} />
      </Spin>
    </Flex>
  );
}

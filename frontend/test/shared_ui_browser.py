"""Run with python -B frontend/test/shared_ui_browser.py using Playwright and Chrome."""
import subprocess
import unittest
from pathlib import Path

from playwright.sync_api import sync_playwright, expect

# Load the actual components without starting a web server or writing build output.
BUILD = """
import { build } from 'vite';
const result = await build({
  configFile: false,
  resolve: { alias: { '@': process.cwd() + '/src' } },
  logLevel: 'error',
  define: {
    'process.env.NODE_ENV': JSON.stringify('production'),
    'import.meta.env.VITE_API_BASE_URL': JSON.stringify('/api/v1')
  },
  build: {
    write: false,
    rollupOptions: {
      input: 'test/sharedUi.fixture.jsx',
      output: { format: 'iife', inlineDynamicImports: true }
    }
  }
});
process.stdout.write(result.output.find(file => file.isEntry).code);
"""


class SharedUI(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.bundle = subprocess.check_output(
            ['node', '--input-type=module', '-e', BUILD],
            cwd=Path(__file__).resolve().parents[1], encoding='utf8')
        runtime = sync_playwright().start()
        cls.addClassCleanup(runtime.stop)
        cls.browser = runtime.chromium.launch(channel='chrome')
        cls.addClassCleanup(cls.browser.close)

    def setUp(self):
        self.page = self.browser.new_page()
        self.addCleanup(self.page.close)
        # Give the auth store a storage origin while keeping all requests offline.
        self.posts = []
        self.fail_preview = False
        self.page.route('**/*', self.serve_fixture)
        self.page.goto('https://fixture.test/')
        self.page.add_script_tag(content=self.bundle)
        self.page.set_default_timeout(3000)
        self.press = self.page.keyboard.press

    def test_marketplace_search(self):
        from urllib.parse import parse_qs, urlsplit
        requests = []

        def respond(route):
            url = urlsplit(route.request.url)
            resource = url.path.split('/')[-1]
            data = []
            if resource == 'subjects':
                data = [dict(id=str(i), name='Toán ' + str(i)) for i in range(8)]
            elif resource in ('tutors', 'services'):
                params = parse_qs(url.query)
                requests.append((resource, params.get('search', [''])[0], params['pageNumber'][0]))
                item = dict(id='1', title='Toán lớp 12', fullName='Nguyễn Toàn', subjects=['Toán'])
                data = dict(items=[item], totalCount=60, pageNumber=int(params['pageNumber'][0]), pageSize=12)
            route.fulfill(json={'success': True, 'data': data})

        self.page.route('**/api/v1/**', respond)
        for resource, width in [('tutors', 1280), ('services', 390)]:
            requests.clear()
            self.page.set_viewport_size(dict(width=width, height=800))
            self.page.evaluate("hash => location.hash = hash", '/' + resource + '?page=3&q=abc')
            field = self.page.get_by_role('combobox').first
            expect(field).to_have_value('abc')
            expect(self.page.locator('[data-discovery-loading="false"]')).to_be_visible()
            field.fill('toa')
            field.fill('toan')
            options = self.page.locator('[role=listbox] [role=option]')
            expect(options).to_have_count(6)
            self.press('Escape')
            expect(options).to_have_count(0)
            self.page.wait_for_timeout(500)
            self.assertEqual(requests, [(resource, 'abc', '3'), (resource, 'toan', '1')])
            self.assertNotIn('page=', self.page.url)
            expect(self.page.locator('mark').first).to_be_visible()
            self.press('ArrowDown')
            self.press('ArrowUp')
            self.press('Enter')
            expect(field).to_have_value('Toán 5')
            field.fill('toa')
            options.first.click()
            expect(field).to_have_value('Toán 0')
            field.fill('toan')
            self.page.locator('h1').first.click()
            expect(options).to_have_count(0)

    def test_resume_work_and_admin_review(self):
        jobs, decisions = [], []

        def respond(route):
            path = route.request.url.split('/api/v1/')[-1]
            if path == 'tutors/me/resume':
                data = dict(experiences=jobs, qualifications=[])
            elif path == 'tutors/me/experiences':
                jobs.append(dict(id='job', **route.request.post_data_json))
                data = 'job'
            elif path == 'admin/tutor-qualifications':
                data = [] if decisions else [dict(id='cert', kind='certifications', title='IELTS',
                    tutorName='Minh', institution='Issuer', submittedAt='2026-01-01', score='8.5')]
            elif path == 'admin/tutor-qualifications/certifications/cert/review':
                decisions.append(route.request.post_data_json)
                data = 'cert'
            else:
                return route.abort()
            route.fulfill(json={'success': True, 'data': data})

        self.page.route('**/api/v1/**', respond)
        self.page.evaluate("location.hash = '/resume'")
        self.button('Kinh nghiệm').click()
        self.button('+ Thêm kinh nghiệm').click()
        self.page.locator('[name=organization]').fill('FTU')
        self.page.locator('[name=position]').fill('Lecturer')
        self.page.locator('[name=startDate]').fill('2021-08-01')
        self.button('Lưu kinh nghiệm').click()
        expect(self.page.get_by_text('Lecturer', exact=True)).to_be_visible()
        self.assertIsNone(jobs[0]['endDate'])
        self.page.evaluate("location.hash = '/qualifications'")
        self.page.locator('summary').click()
        self.button('Duyệt').click()
        self.page.get_by_role('dialog').get_by_role('button', name='Duyệt', exact=True).click()
        expect(self.page.get_by_text('Chưa có yêu cầu mới.')).to_be_visible()
        self.assertTrue(decisions[0]['approve'])

    def button(self, name):
        return self.page.get_by_role('button', name=name, exact=True)

    def serve_fixture(self, route):
        if route.request.resource_type == 'document':
            return route.fulfill(content_type='text/html', body='<body style="overflow:auto"><div id="root"></div></body>')
        if route.request.method == 'POST':
            self.posts.append(route.request.url)
            if route.request.url.endswith('/admin/disputes/test-case/allocation-preview') and not self.fail_preview:
                return route.fulfill(json={'success': True, 'data': {
                    'gross': 500000, 'studentRefund': 200000, 'tutorNet': 270000,
                    'platformFee': 30000, 'feeRate': 0.1, 'canResolve': True}})
        route.abort()

    def test_direct_notification_link_only_updates_count_after_a_successful_read(self):
        item = dict(id='notice', title='Private update', message='Details', isRead=False)
        attempts = []

        def respond(route):
            path = route.request.url.split('/api/v1/')[-1]
            if path == 'notifications/notice':
                data = item
            elif path == 'notifications/unread-count':
                data = {'unreadCount': 0 if item['isRead'] else 1}
            elif path == 'conversations/unread-count':
                data = {'unreadCount': 0}
            elif path == 'notifications/notice/read' and route.request.method == 'PATCH':
                attempts.append(path)
                item['isRead'] = len(attempts) == 2
                data = {'success': item['isRead']}
            else:
                return route.abort()
            route.fulfill(json={'success': True, 'data': data})

        self.page.route('**/api/v1/**', respond)
        self.page.evaluate("location.hash = '/app/notifications/notice'")
        badge = self.page.get_by_label('Unread notifications')
        expect(self.button('Thử lại')).to_be_visible()
        expect(badge).to_have_text('1')
        self.button('Thử lại').click()
        expect(self.page.get_by_role('heading', name='Private update')).to_be_visible()
        expect(badge).to_have_text('0')
        self.assertEqual(len(attempts), 2)

    def test_notifications_share_the_badge_count_without_refreshing_chat(self):
        items = [dict(id=key, title=key, message='Reminder', isRead=False,
                      createdAt='2026-01-01T00:00:00Z') for key in ['First', 'Second']]
        requests = []

        def respond(route):
            path = route.request.url.split('/api/v1/')[-1].split('?')[0]
            requests.append(path)
            if path == 'notifications':
                data = {'items': items, 'hasMore': False}
            elif path == 'notifications/unread-count':
                data = {'unreadCount': sum(not item['isRead'] for item in items)}
            elif path == 'conversations/unread-count':
                data = {'unreadCount': 4}
            elif path == 'notifications/First/read' and route.request.method == 'PATCH':
                items[0]['isRead'] = True
                data = {'success': True}
            elif path == 'notifications/read-all' and route.request.method == 'PATCH':
                items[1]['isRead'] = True
                data = {'markedCount': 1}
            else:
                return route.abort()
            route.fulfill(json={'success': True, 'data': data})

        self.page.route('**/api/v1/**', respond)
        self.page.evaluate("location.hash = '/app/notifications'")
        badge = self.page.get_by_label('Unread notifications')
        expect(badge).to_have_text('2')
        expect(self.button('Đọc tất cả')).to_be_enabled()
        self.assertEqual(requests.count('notifications/unread-count'), 1)
        self.button('Đánh dấu đã đọc: First').click()
        expect(badge).to_have_text('1')
        self.button('Đọc tất cả').click()
        expect(badge).to_have_text('0')
        expect(self.button('Đọc tất cả')).to_be_disabled()
        self.assertEqual(requests.count('conversations/unread-count'), 1)
        self.assertEqual(requests.count('notifications/First/read'), 1)
        self.assertEqual(requests.count('notifications/read-all'), 1)

    def test_dispute_preview_requires_new_verification_after_reverting_edits(self):
        decision = self.page.get_by_role('combobox', name='Phương án xử lý')
        amount = self.page.get_by_role('spinbutton', name='Số tiền hoàn')
        notes = self.page.get_by_role('textbox', name='Căn cứ và kết luận')
        preview = self.button('Kiểm tra phân bổ')
        submit = self.button('Xác nhận phân bổ')
        verified = self.page.get_by_role('checkbox')
        decision.select_option('StudentWinsPartialRefund')
        amount.fill('200000')
        notes.fill('Đã đối chiếu bằng chứng.')
        self.fail_preview = True
        preview.click()
        expect(self.page.get_by_role('alert').filter(has_text='Chưa kiểm tra được')).to_be_visible()
        expect(notes).to_have_value('Đã đối chiếu bằng chứng.')
        expect(amount).to_have_value('200000')
        self.fail_preview = False
        preview.click()
        for field, other in [(decision, 'StudentWinsFullRefund'), (amount, '150000'), (notes, 'Căn cứ bổ sung.')]:
            with self.subTest(field=str(field)):
                verified.check()
                expect(submit).to_be_enabled()
                original = field.input_value()
                edit = field.select_option if field is decision else field.fill
                edit(other)
                expect(submit).to_have_count(0)
                edit(original)
                expect(submit).to_have_count(0)
                preview.click()
                expect(verified).not_to_be_checked()
                expect(submit).to_be_disabled()
        verified.check()
        submit.click()
        self.button('Hủy').click()
        expect(self.page.get_by_role('dialog')).to_have_count(0)
        expect(submit).to_be_enabled()
        self.assertEqual(self.posts, ['https://fixture.test/api/v1/admin/disputes/test-case/allocation-preview'] * 5)

    def begin_cancel(self, kind):
        self.pending = []
        self.gets = []
        self.cancelled = False
        self.refresh_error = False

        def respond(route):
            path = route.request.url.split('/api/v1/')[-1]
            if route.request.method == 'POST':
                self.pending.append(route)
                return
            self.gets.append(path)
            key = path.split('/')[-1]
            if self.refresh_error and path == 'enrollments/A':
                return route.fulfill(status=500, json={'success': False})
            status = 'Cancelled' if self.cancelled and key == 'A' else 'Active'
            session = dict(id=key, enrollmentId=key, sessionNumber=1, sessionPrice=300000,
                           status='Cancelled' if status == 'Cancelled' else 'Unscheduled')
            if path.startswith('enrollments/'):
                data = dict(id=key, serviceTitle='Course ' + key, status=status, totalPrice=300000,
                            totalSessions=1, sessionDurationMinutes=60, sessions=[session],
                            studentName='Student', tutorName='Tutor', studentAvatarUrl=None,
                            tutorAvatarUrl=None, releasedAmount=0, refundedAmount=300000 if self.cancelled else 0)
            elif path == 'disputes/my':
                data = []
            elif path.endswith('/learning-record'):
                data = None
            else:
                data = session
            route.fulfill(json={'success': True, 'data': data})

        self.page.route('**/api/v1/**', respond)
        self.page.evaluate("kind => location.hash = '/' + kind + '/A'", kind)
        if kind == 'sessions':
            self.button('Thêm thao tác').click()
            self.page.get_by_text('Hủy buổi học', exact=True).click()
        else:
            self.button('Dừng khóa học').click()
        self.page.get_by_role('dialog').locator('textarea').fill('Changed study schedule')
        submit = 'Xác nhận dừng' if kind == 'enrollments' else 'Xác nhận hủy buổi học'
        with self.page.expect_request(lambda req: req.method == 'POST'):
            self.button(submit).click()
        self.assertEqual(len(self.pending), 1)
        self.assertTrue(self.pending[0].request.url.endswith(f'/{kind}/A/cancel'))

    def finish_cancel(self, success=True):
        self.cancelled = success
        with self.page.expect_request_finished(lambda req: req.method == 'POST'):
            self.pending[0].fulfill(status=200 if success else 409, json={
                'success': success, 'message': 'Old cancellation failed',
                'data': {'id': 'A', 'serviceTitle': 'Course A', 'status': 'Cancelled'}})
        self.page.evaluate('() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))')

    def test_cancel_refreshes_tuition(self):
        self.begin_cancel('enrollments')
        self.finish_cancel()
        expect(self.page.get_by_text('Đã hoàn tiền', exact=True)).to_be_visible()
        self.assertEqual(self.gets.count('enrollments/A'), 3)  # initial, preflight, refresh
        self.assertNotIn('enrollments', self.gets)

    def test_cancel_session_reloads_session_and_enrollment(self):
        self.begin_cancel('sessions')
        self.finish_cancel()
        expect(self.page.get_by_text('Course A', exact=True).first).to_be_visible()
        self.assertEqual(self.gets.count('sessions/A'), 2)
        self.assertEqual(self.gets.count('enrollments/A'), 2)
        self.assertNotIn('enrollments', self.gets)

    def test_cancel_refresh_failure_hides_old_balance(self):
        self.begin_cancel('enrollments')
        self.refresh_error = True
        self.finish_cancel()
        expect(self.page.get_by_text('Đang giữ học phí', exact=True)).to_have_count(0)
        self.assertEqual(self.gets.count('enrollments/A'), 3)

    def assert_route_change(self, kind, success):
        self.begin_cancel(kind)
        self.page.evaluate("kind => location.hash = '/' + kind + '/B'", kind)
        title = self.page.get_by_text('Course B', exact=True).first
        expect(title).to_be_visible()
        before = self.gets.copy()
        self.finish_cancel(success)
        expect(title).to_be_visible()
        self.assertEqual(self.gets, before)
        expect(self.page.get_by_text('Old cancellation failed')).to_have_count(0)
        expect(self.page.get_by_text('Trạng thái lớp học vừa thay đổi.', exact=False)).to_have_count(0)

    def test_enrollment_late_success(self):
        self.assert_route_change('enrollments', True)

    def test_enrollment_late_failure(self):
        self.assert_route_change('enrollments', False)

    def test_session_late_success(self):
        self.assert_route_change('sessions', True)

    def test_session_late_failure(self):
        self.assert_route_change('sessions', False)

    def test_tabs(self):
        for index in (0, 1):
            tabs = self.page.get_by_role('tablist').nth(index).get_by_role('tab')
            tabs.first.click()
            for key, target in [('ArrowLeft', 2), ('ArrowRight', 0), ('End', 2), ('Home', 0), ('ArrowRight', 1)]:
                self.press(key)
                expect(tabs.nth(target)).to_be_focused()
                expect(tabs.nth(target)).to_have_attribute('aria-selected', 'true')
                self.assertEqual(tabs.evaluate_all('els => els.map(e => e.tabIndex)'), [
                    0 if i == target else -1 for i in range(3)])
                expect(self.page.get_by_role('tabpanel').nth(index)).to_have_text(
                    ['One panel', 'Two panel', 'Three panel'][target])

    def test_modal(self):
        trigger = self.button('Open modal')
        trigger.click()
        expect(self.button('Đóng')).to_be_focused()
        self.press('Shift+Tab')
        expect(self.button('Last')).to_be_focused()
        self.press('Tab')
        expect(self.button('Đóng')).to_be_focused()
        self.press('Escape')
        expect(trigger).to_be_focused()
        self.assertEqual(self.page.evaluate('document.body.style.overflow'), 'auto')

    def test_nested_dialog(self):
        trigger = self.button('Open drawer')
        trigger.click()
        self.button('Ask').click()
        expect(self.button('Hủy')).to_be_focused()
        self.press('Shift+Tab')
        expect(self.button('Xác nhận')).to_be_focused()
        self.press('Escape')
        expect(self.page.get_by_role('dialog')).to_have_count(1)
        expect(self.button('Ask')).to_be_focused()
        self.assertEqual(self.page.evaluate('document.body.style.overflow'), 'hidden')
        self.press('Escape')
        expect(trigger).to_be_focused()
        self.assertEqual(self.page.evaluate('document.body.style.overflow'), 'auto')

    def test_callouts(self):
        for tone in ('info', 'success', 'warning', 'danger', 'neutral'):
            role = 'alert' if tone in ('warning', 'danger') else 'status'
            expect(self.page.get_by_role(role).filter(has_text=tone)).to_have_count(1)


if __name__ == '__main__':
    unittest.main()

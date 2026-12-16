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

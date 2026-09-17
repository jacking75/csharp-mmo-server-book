async page => {
  await page.goto('http://127.0.0.1:8765/gallery.html');
  const { total, pageSize, initialPages } = await page.evaluate(() => ({
    total: assets.length,
    pageSize: PAGE_SIZE,
    initialPages: INITIAL_PAGES,
  }));
  const initial = await page.locator('.card').count();
  if (total < 900) throw new Error('어셋 목록이 불완전하다.');
  if (initial !== Math.min(total, pageSize * initialPages)) throw new Error(`초기 지연 로딩 개수가 다르다: ${initial}`);

  const invalid = await page.evaluate(async () => {
    const results = await Promise.all(assets.map(a => new Promise(resolve => {
      const image = new Image();
      image.onload = () => resolve(image.width === a.Width * a.Frames && image.height === a.Height ? null : a.Key);
      image.onerror = () => resolve(a.Key);
      image.src = 'TestClient/Textures/' + a.Key + '.png';
    })));
    return results.filter(Boolean);
  });
  if (invalid.length) throw new Error('이미지/시트 크기 오류: ' + invalid.join(','));

  await page.evaluate(() => window.scrollTo(0, document.body.scrollHeight));
  await page.waitForFunction(previous => document.querySelectorAll('.card').length > previous, initial);
  if (await page.locator('.card').count() > initial + pageSize) throw new Error('한 번에 한 페이지보다 많이 추가됐다.');

  await page.locator('#search').fill('npc_slime');
  if (await page.locator('.card').count() !== 10) throw new Error('검색 결과가 다르다.');
  await page.locator('#search').fill('');
  await page.locator('#category').selectOption('item');
  if (!(await page.locator('.card').count())) throw new Error('아이템·장비 필터가 비었다.');
  if (await page.locator('.card:not([data-category="item"])').count()) throw new Error('분류 필터에 다른 리소스가 섞였다.');
  await page.locator('#category').selectOption('');
  await page.locator('#motion').selectOption('animated');
  if (!(await page.locator('.card').count())) throw new Error('애니메이션 필터가 비었다.');
  if (await page.locator('.sprite[data-fps="0"]').count()) throw new Error('애니메이션 필터에 정적 이미지가 섞였다.');
  await page.locator('#motion').selectOption('');

  await page.locator('#search').fill('fx_portal');
  const sprite = page.locator('.card .sprite');
  const before = await sprite.evaluate(e => e.style.backgroundPosition);
  await page.waitForFunction(value => document.querySelector('.card .sprite').style.backgroundPosition !== value, before);
  await page.locator('#pause').click();
  const paused = await sprite.evaluate(e => e.style.backgroundPosition);
  await page.waitForTimeout(200);
  if (await sprite.evaluate(e => e.style.backgroundPosition) !== paused) throw new Error('일시정지가 동작하지 않는다.');

  await page.locator('#pause').click();
  await page.locator('#search').fill('icon_item');
  await page.setViewportSize({ width: 1440, height: 980 });
  await page.screenshot({ path: 'TestClient/Assets/verification/gallery.png' });
  return { assets: total, initialCards: initial, imagesVerified: total, search: 'passed', category: 'passed', motion: 'passed', infiniteScroll: 'passed', animation: 'passed' };
}

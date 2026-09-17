async page => {
  await page.goto('http://127.0.0.1:8765/Assets/gallery.html');
  const count = await page.locator('.card').count();
  if (count < 400) throw new Error('어셋 목록이 불완전하다.');
  const invalid = await page.evaluate(async () => {
    const results = await Promise.all(assets.map(a => new Promise(resolve => {
      const image = new Image();
      image.onload = () => resolve(image.width === a.Width * a.Frames && image.height === a.Height ? null : a.Key);
      image.onerror = () => resolve(a.Key);
      image.src = '../Textures/' + a.Key + '.png';
    })));
    return results.filter(Boolean);
  });
  if (invalid.length) throw new Error('이미지/시트 크기 오류: ' + invalid.join(','));
  await page.locator('#search').fill('npc_slime');
  if (await page.locator('.card:visible').count() !== 10) throw new Error('검색 결과가 다르다.');
  await page.locator('#search').fill('');
  await page.locator('#group').selectOption('icon_');
  if (!(await page.locator('.card:visible').count())) throw new Error('아이콘 필터가 비었다.');
  await page.locator('#group').selectOption('');
  await page.locator('#search').fill('fx_portal');
  const sprite = page.locator('.card:visible .sprite');
  const before = await sprite.evaluate(e => e.style.backgroundPosition);
  await page.waitForFunction(value => document.querySelector('.card:not([hidden]) .sprite').style.backgroundPosition !== value, before);
  await page.locator('#pause').click();
  const paused = await sprite.evaluate(e => e.style.backgroundPosition);
  await page.waitForTimeout(200);
  if (await sprite.evaluate(e => e.style.backgroundPosition) !== paused) throw new Error('일시정지가 동작하지 않는다.');
  await page.locator('#pause').click();
  await page.locator('#search').fill('icon_skill');
  await page.setViewportSize({ width: 1440, height: 980 });
  await page.screenshot({ path: 'TestClient/Assets/verification/gallery.png' });
  return { assets: count, imagesVerified: count, search: 'passed', filter: 'passed', animation: 'passed', pause: 'passed' };
}

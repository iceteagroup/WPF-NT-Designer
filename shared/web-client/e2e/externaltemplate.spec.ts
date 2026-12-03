// Copyright (c) Ice Tea Group LLC.
// Licensed under the MIT license.

import { execFileSync } from 'node:child_process';
import { cpSync, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { expect, test, type Page } from '@playwright/test';
import { startServer, type RunningServer } from './server';

// Phase 15h: Edit Template > Edit Current on a control whose template is in App.xaml opens App.xaml's designer on
// the template (a new tab standalone), where its parts are edited on a preview control, as Visual Studio does.
const VIEW = `<Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        Width="600" Height="400">
    <Button x:Name="ok" Canvas.Left="20" Canvas.Top="20" Width="100" Height="30" Content="OK" Template="{StaticResource AppRound}"/>
</Canvas>
`;

const APP = `<Application xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
    <Application.Resources>
        <ControlTemplate x:Key="AppRound" TargetType="{x:Type Button}">
            <Border x:Name="chrome" Background="LightBlue" BorderBrush="Navy" BorderThickness="1" CornerRadius="4">
                <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
            </Border>
        </ControlTemplate>
    </Application.Resources>
</Application>
`;

const repo = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..');
const projectDir = join(repo, 'artifacts', 'test-projects', `e2e-template-${process.pid}`);
const project = join(projectDir, 'CustomControls.csproj');
const file = join(projectDir, 'Orders.xaml');
let server: RunningServer;

test.beforeAll(() => {
  rmSync(projectDir, { recursive: true, force: true });
  mkdirSync(projectDir, { recursive: true });
  cpSync(join(repo, 'samples', 'CustomControls'), projectDir, { recursive: true, filter: src => !/[\\/](bin|obj)$/.test(src) });
  writeFileSync(join(projectDir, 'App.xaml'), APP);
  execFileSync('dotnet', ['build', project, '-c', 'Debug', '-nologo', '-v:q'], { stdio: 'inherit' });
});

test.afterAll(() => {
  rmSync(projectDir, { recursive: true, force: true });
});

test.beforeEach(async ({ page }) => {
  test.setTimeout(120_000);
  writeFileSync(file, VIEW);
  server = await startServer(['--project', project, '--file', file]);
  await page.setViewportSize({ width: 1200, height: 800 });
  await page.goto(server.url);
  await expect(page.locator('#surface')).toHaveAttribute('data-frames', /^[1-9]/);
});

test.afterEach(async () => {
  await server?.stop();
});

const item = (page: Page, label: string) => page.locator('.context-menu-item', { has: page.locator('.context-menu-label', { hasText: new RegExp(`^${label}$`) }) });

test("Edit Current opens App.xaml's designer on the template", async ({ page, context }) => {
  const box = (await page.locator('#overlay').boundingBox())!;
  await page.mouse.click(box.x + 70, box.y + 35, { button: 'right' });
  await item(page, 'Edit Template').hover();
  const opened = context.waitForEvent('page');
  await item(page, 'Edit Current').click();
  const app = await opened;

  // The other designer shows App.xaml with the template entered on a preview button.
  await expect(app.locator('#scope-bar')).toBeVisible({ timeout: 30_000 });
  await expect(app.locator('#scope-control')).toHaveText('ControlTemplate');
  await expect(app.locator('#surface')).not.toHaveAttribute('data-selection', '');

  // The view that asked stays as it was.
  await expect(page.locator('#scope-bar')).toBeHidden();
  await app.close();
});

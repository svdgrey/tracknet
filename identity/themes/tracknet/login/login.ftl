<!doctype html>
<html lang="uk">
<head>
  <meta charset="UTF-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>VITEX TRACK NET</title>
  <link rel="icon" href="${url.resourcesPath}/assets/layout/images/favicon.png">
  <link rel="stylesheet" href="${url.resourcesPath}/assets/pages/primeng.min.css">
  <link rel="stylesheet" href="${url.resourcesPath}/assets/theme/theme-dark-blue.css">
  <link rel="stylesheet" href="${url.resourcesPath}/assets/layout/css/layout-dark-blue.css">
  <link rel="stylesheet" href="${url.resourcesPath}/login.css">
</head>
<body>
<div class="layout-wrapper layout-compact">
  <div class="layout-container menu-layout-overlay">
    <div class="layout-main"><div class="layout-content">
      <div class="login-bg">
        <div class="card login-panel ui-fluid">
          <div class="ui-g">
            <div class="ui-g-12"><img src="${url.resourcesPath}/assets/layout/images/logo.png" alt="VITEX TRACK NET"></div>
            <form id="kc-form-login" action="${url.loginAction}" method="post">
              <div class="form-group ui-g-12">
                <label for="username">Ім'я користувача</label>
                <input id="username" type="text" class="ui-inputtext ui-corner-all ui-state-default ui-widget" name="username" value="${(login.username!'')}" autocomplete="username" required autofocus>
              </div>
              <div class="form-group ui-g-12">
                <label for="password">Пароль</label>
                <input id="password" type="password" class="ui-inputtext ui-corner-all ui-state-default ui-widget" name="password" autocomplete="current-password" required>
              </div>
              <input type="hidden" name="credentialId" value="${(auth.selectedCredential!'')}">
              <input type="submit" name="login" value="Увійти" class="ui-button ui-widget ui-state-default ui-corner-all">
            </form>
            <form action="${url.loginAction}" method="post" class="guest-form">
              <input type="hidden" name="username" value="guest">
              <input type="hidden" name="password" value="guest">
              <button type="submit" class="ui-button ui-widget ui-state-default ui-corner-all">Увійти як гість</button>
            </form>
          </div>
        </div>
      </div>
    </div></div>
  </div>
</div>
<#if message?has_content>
  <div class="login-message" role="alert"><strong>Авторизація</strong><p>Некоректне ім'я користувача або пароль, або вхід тимчасово обмежено.</p></div>
</#if>
</body>
</html>

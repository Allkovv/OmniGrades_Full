'use strict';

const loginForm = document.getElementById('login-form');
const errorText = document.getElementById('login-error');

async function request(url, data) {
    const response = await fetch(url, {
        method: 'POST',
        credentials: 'same-origin',
        headers: {
            'Content-Type': 'application/json',
            'X-Omni-Request': '1'
        },
        body: JSON.stringify(data)
    });

    const result = await response.json();
    if (!response.ok) {
        throw new Error(result.error || 'Не удалось войти.');
    }
    return result;
}

fetch('/api/session', { credentials: 'same-origin' }).then(response => {
    if (response.ok) window.location.replace('/main.html');
});

loginForm.addEventListener('submit', async event => {
    event.preventDefault();
    errorText.textContent = '';
    const button = loginForm.querySelector('button[type="submit"]');
    button.disabled = true;
    try {
        await request('/api/login', {
            username: document.getElementById('username').value.trim(),
            password: document.getElementById('password').value
        });
        window.location.replace('/main.html');
    } catch (error) {
        errorText.textContent = error.message;
    } finally {
        button.disabled = false;
    }
});
